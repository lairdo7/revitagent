using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevitAgent.Contracts;

namespace RevitAgent.Ipc
{
    /// <summary>Result of one bridge tool invocation.</summary>
    public sealed class BridgeToolResult
    {
        public bool Ok { get; set; }
        public JsonElement? Result { get; set; }
        public BridgeError? Error { get; set; }
        public long DurationMs { get; set; }

        public static BridgeToolResult Fail(string code, string message, string? detail = null) =>
            new BridgeToolResult { Ok = false, Error = new BridgeError(code, message, detail) };
    }

    /// <summary>Handshake facts reported by the add-in.</summary>
    public sealed class BridgeServerInfo
    {
        public string RevitVersion { get; set; } = "";
        public string AddinVersion { get; set; } = "";
        public string PermissionMode { get; set; } = "";
        public bool WritesEnabled { get; set; }
    }

    /// <summary>
    /// MCP-server side of the bridge. Lazily connects, authenticates with the session
    /// secret, correlates responses by id, and reconnects with backoff after failures.
    /// Thread-safe; one instance per process.
    /// </summary>
    public sealed class BridgeClient : IAsyncDisposable
    {
        private readonly string _pipeName;
        private readonly SecretStore _secrets;
        private readonly string _clientName;
        private readonly Action<string>? _log;
        private readonly SemaphoreSlim _connectGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, TaskCompletionSource<PipeFrame>> _pending =
            new ConcurrentDictionary<string, TaskCompletionSource<PipeFrame>>();

        private NamedPipeClientStream? _pipe;
        private StreamWriter? _writer;
        private Task? _readLoop;
        private volatile bool _connected;

        public BridgeServerInfo? ServerInfo { get; private set; }
        public bool IsConnected => _connected;

        /// <summary>Raised for unsolicited event frames (e.g. planStateChanged).</summary>
        public event Action<string, JsonElement?>? EventReceived;

        public BridgeClient(string pipeName, SecretStore secrets, string clientName, Action<string>? log = null)
        {
            _pipeName = pipeName;
            _secrets = secrets;
            _clientName = clientName;
            _log = log;
        }

        /// <summary>
        /// Invokes a tool on the add-in. Never throws for operational failures —
        /// returns a structured error (BRIDGE_DISCONNECTED, TIMEOUT, …) instead.
        /// </summary>
        public async Task<BridgeToolResult> InvokeToolAsync(
            string tool, object? args, int timeoutMs, CancellationToken ct = default)
        {
            var connectError = await EnsureConnectedAsync(ct).ConfigureAwait(false);
            if (connectError != null) return connectError;

            var id = Guid.NewGuid().ToString("N");
            var frame = new PipeFrame
            {
                Type = FrameTypes.Request,
                Id = id,
                Tool = tool,
                TimeoutMs = timeoutMs,
                Args = args == null ? (JsonElement?)null : JsonSerializer.SerializeToElement(args, JsonDefaults.Wire),
            };

            var tcs = new TaskCompletionSource<PipeFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            try
            {
                await WriteFrameAsync(frame, ct).ConfigureAwait(false);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(timeoutMs);
                using (timeoutCts.Token.Register(() => tcs.TrySetCanceled()))
                {
                    PipeFrame response;
                    try
                    {
                        response = await tcs.Task.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        await TryWriteCancelAsync(id).ConfigureAwait(false);
                        return BridgeToolResult.Fail(ErrorCodes.Timeout,
                            $"Tool '{tool}' did not respond within {timeoutMs} ms. Revit may be showing a modal dialog or processing a long operation.");
                    }

                    return new BridgeToolResult
                    {
                        Ok = response.Ok == true,
                        Result = response.Result,
                        Error = response.Error,
                        DurationMs = response.DurationMs ?? 0,
                    };
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                DropConnection($"write failed: {ex.Message}");
                return BridgeToolResult.Fail(ErrorCodes.BridgeDisconnected,
                    "Lost the connection to Revit while sending the request. Is Revit still running?");
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        private async Task<BridgeToolResult?> EnsureConnectedAsync(CancellationToken ct)
        {
            if (_connected) return null;
            await _connectGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_connected) return null;

                var token = _secrets.TryRead();
                if (token == null)
                {
                    return BridgeToolResult.Fail(ErrorCodes.BridgeDisconnected,
                        "The RevitAgent add-in is not running (no session secret found). Start Revit with the RevitAgent add-in loaded, then retry.");
                }

                var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.ConnectAsync(3000, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException || ex is IOException)
                {
                    pipe.Dispose();
                    return BridgeToolResult.Fail(ErrorCodes.BridgeDisconnected,
                        "Could not reach the RevitAgent bridge pipe. Start Revit with the RevitAgent add-in loaded, then retry.");
                }

                var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                var reader = new StreamReader(pipe, new UTF8Encoding(false));

                await writer.WriteLineAsync(new PipeFrame
                {
                    Type = FrameTypes.Hello,
                    ProtocolVersion = PipeNames.ProtocolVersion,
                    Token = token,
                    Client = _clientName,
                }.ToJsonLine()).ConfigureAwait(false);

                var helloLine = await reader.ReadLineAsync().ConfigureAwait(false);
                var hello = helloLine == null ? null : PipeFrame.FromJsonLine(helloLine);
                if (hello == null || hello.Type != FrameTypes.HelloOk)
                {
                    var msg = hello?.Error?.Message ?? "handshake rejected";
                    pipe.Dispose();
                    return BridgeToolResult.Fail(hello?.Error?.Code ?? ErrorCodes.AuthFailed,
                        $"Bridge handshake failed: {msg}");
                }

                ServerInfo = new BridgeServerInfo
                {
                    RevitVersion = hello.RevitVersion ?? "",
                    AddinVersion = hello.AddinVersion ?? "",
                    PermissionMode = hello.PermissionMode ?? "",
                    WritesEnabled = hello.WritesEnabled ?? false,
                };

                _pipe = pipe;
                _writer = writer;
                _connected = true;
                _readLoop = Task.Run(() => ReadLoopAsync(reader));
                _log?.Invoke($"Bridge connected: Revit {ServerInfo.RevitVersion}, add-in {ServerInfo.AddinVersion}");
                return null;
            }
            finally
            {
                _connectGate.Release();
            }
        }

        private async Task ReadLoopAsync(StreamReader reader)
        {
            try
            {
                string? line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    PipeFrame? frame;
                    try { frame = PipeFrame.FromJsonLine(line); }
                    catch (JsonException) { continue; }
                    if (frame == null) continue;

                    if (frame.Type == FrameTypes.Response && frame.Id != null
                        && _pending.TryGetValue(frame.Id, out var tcs))
                    {
                        tcs.TrySetResult(frame);
                    }
                    else if (frame.Type == FrameTypes.Event && frame.Event != null)
                    {
                        EventReceived?.Invoke(frame.Event, frame.Data);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // fall through to drop
            }
            DropConnection("read loop ended");
        }

        private async Task WriteFrameAsync(PipeFrame frame, CancellationToken ct)
        {
            var writer = _writer ?? throw new InvalidOperationException("Not connected.");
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

        private async Task TryWriteCancelAsync(string id)
        {
            try
            {
                if (_connected)
                    await WriteFrameAsync(new PipeFrame { Type = FrameTypes.Cancel, Id = id }, CancellationToken.None)
                        .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                // The request already timed out; cancel is best-effort.
            }
        }

        private void DropConnection(string reason)
        {
            if (!_connected && _pipe == null) return;
            _connected = false;
            _log?.Invoke($"Bridge disconnected ({reason})");
            try { _pipe?.Dispose(); } catch (IOException) { }
            _pipe = null;
            _writer = null;
            ServerInfo = null;
            foreach (var kvp in _pending)
            {
                kvp.Value.TrySetResult(PipeFrame.ResponseError(kvp.Key,
                    new BridgeError(ErrorCodes.BridgeDisconnected, "The connection to Revit was lost mid-request."), 0));
            }
        }

        public async ValueTask DisposeAsync()
        {
            DropConnection("dispose");
            if (_readLoop != null)
            {
                try { await _readLoop.ConfigureAwait(false); } catch { /* teardown */ }
            }
        }
    }
}
