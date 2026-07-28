using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RevitAgent.Contracts;
using RevitAgent.Ipc;
using Xunit;

namespace RevitAgent.UnitTests
{
    /// <summary>
    /// End-to-end bridge tests over a REAL named pipe (no Revit involved): handshake
    /// authentication, request/response correlation, and disconnect behavior.
    /// </summary>
    public class BridgeRoundtripTests : IAsyncLifetime
    {
        private readonly string _pipeName = "revitagent.test." + Guid.NewGuid().ToString("N");
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "revitagent-bridge-" + Guid.NewGuid().ToString("N"));
        private SecretStore _secrets = null!;
        private BridgePipeServer? _server;

        public Task InitializeAsync()
        {
            _secrets = new SecretStore(_dir);
            _secrets.CreateNew();
            _server = new BridgePipeServer(_pipeName, () => _secrets.TryRead(), new EchoSink());
            _server.Start();
            return Task.CompletedTask;
        }

        public Task DisposeAsync()
        {
            _server?.Dispose();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
            return Task.CompletedTask;
        }

        /// <summary>Fake add-in sink.</summary>
        private sealed class EchoSink : IBridgeRequestSink
        {
            public PipeFrame BuildHelloOk() => new PipeFrame
            {
                Type = FrameTypes.HelloOk,
                ProtocolVersion = PipeNames.ProtocolVersion,
                RevitVersion = "2026",
                AddinVersion = "0.1.0",
                PermissionMode = "Preview",
                WritesEnabled = true,
            };

            public void TryCancel(string requestId) { }

            public Task<PipeFrame> HandleRequestAsync(PipeFrame request, CancellationToken ct)
            {
                if (request.Tool == "echo")
                    return Task.FromResult(PipeFrame.ResponseOk(request.Id!, new { echoed = true }, 1));
                return Task.FromResult(PipeFrame.ResponseError(request.Id!,
                    new BridgeError(ErrorCodes.InvalidInput, "unknown tool"), 1));
            }
        }

        [Fact]
        public async Task Authenticated_client_gets_handshake_facts_and_responses()
        {
            await using var client = new BridgeClient(_pipeName, _secrets, "test-client");
            var result = await client.InvokeToolAsync("echo", new { x = 1 }, 5000);

            Assert.True(result.Ok);
            Assert.True(result.Result!.Value.GetProperty("echoed").GetBoolean());
            Assert.Equal("2026", client.ServerInfo!.RevitVersion);
        }

        [Fact]
        public async Task Wrong_token_is_rejected()
        {
            var wrongDir = Path.Combine(Path.GetTempPath(), "revitagent-wrong-" + Guid.NewGuid().ToString("N"));
            try
            {
                var wrongSecrets = new SecretStore(wrongDir);
                wrongSecrets.CreateNew(); // different random token
                await using var client = new BridgeClient(_pipeName, wrongSecrets, "attacker");
                var result = await client.InvokeToolAsync("echo", null, 5000);
                Assert.False(result.Ok);
                Assert.Equal(ErrorCodes.AuthFailed, result.Error!.Code);
            }
            finally
            {
                Directory.Delete(wrongDir, recursive: true);
            }
        }

        [Fact]
        public async Task Missing_addin_reports_bridge_disconnected()
        {
            var emptyDir = Path.Combine(Path.GetTempPath(), "revitagent-empty-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(emptyDir);
            try
            {
                await using var client = new BridgeClient("revitagent.nopipe." + Guid.NewGuid().ToString("N"),
                    new SecretStore(emptyDir), "test");
                var result = await client.InvokeToolAsync("echo", null, 2000);
                Assert.False(result.Ok);
                Assert.Equal(ErrorCodes.BridgeDisconnected, result.Error!.Code);
            }
            finally
            {
                Directory.Delete(emptyDir, recursive: true);
            }
        }

        [Fact]
        public async Task Unknown_tools_return_structured_errors()
        {
            await using var client = new BridgeClient(_pipeName, _secrets, "test-client");
            var result = await client.InvokeToolAsync("no_such_tool", null, 5000);
            Assert.False(result.Ok);
            Assert.Equal(ErrorCodes.InvalidInput, result.Error!.Code);
        }
    }
}
