using System;
using System.IO;
using System.Text.Json;
using RevitAgent.Contracts;
using RevitAgent.Ipc;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class IpcTests
    {
        [Fact]
        public void Pipe_names_are_deterministic_and_user_specific()
        {
            var a1 = PipeNames.ForUser("MACHINE", "S-1-5-21-1");
            var a2 = PipeNames.ForUser("MACHINE", "S-1-5-21-1");
            var b = PipeNames.ForUser("MACHINE", "S-1-5-21-2");
            Assert.Equal(a1, a2);
            Assert.NotEqual(a1, b);
            Assert.StartsWith("revitagent.v1.", a1);
            Assert.DoesNotContain("S-1-5", a1); // no identity leak in the kernel object name
        }

        [Fact]
        public void Secret_store_roundtrip_and_delete()
        {
            var dir = Path.Combine(Path.GetTempPath(), "revitagent-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SecretStore(dir);
                Assert.Null(store.TryRead());
                var token = store.CreateNew();
                Assert.False(string.IsNullOrWhiteSpace(token));
                Assert.Equal(token, store.TryRead());
                Assert.True(Convert.FromBase64String(token).Length == 32);

                var rotated = store.CreateNew();
                Assert.NotEqual(token, rotated);

                store.Delete();
                Assert.Null(store.TryRead());
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void Frames_roundtrip_through_json_lines()
        {
            var frame = new PipeFrame
            {
                Type = FrameTypes.Request,
                Id = "abc123",
                Tool = ToolNames.QueryElements,
                TimeoutMs = 30000,
                Args = JsonSerializer.SerializeToElement(new { fabricationOnly = true }),
            };
            var line = frame.ToJsonLine();
            Assert.DoesNotContain('\n', line);

            var parsed = PipeFrame.FromJsonLine(line)!;
            Assert.Equal(FrameTypes.Request, parsed.Type);
            Assert.Equal("abc123", parsed.Id);
            Assert.Equal(ToolNames.QueryElements, parsed.Tool);
            Assert.True(parsed.Args!.Value.GetProperty("fabricationOnly").GetBoolean());
        }

        [Fact]
        public void Unknown_frame_properties_are_ignored_for_forward_compatibility()
        {
            var parsed = PipeFrame.FromJsonLine(
                "{\"type\":\"response\",\"id\":\"x\",\"ok\":true,\"futureField\":123}");
            Assert.NotNull(parsed);
            Assert.True(parsed!.Ok);
        }

        [Fact]
        public void Error_frames_carry_stable_codes()
        {
            var frame = PipeFrame.ResponseError("id1",
                new BridgeError(ErrorCodes.PlanNotApproved, "not approved"), 5);
            var parsed = PipeFrame.FromJsonLine(frame.ToJsonLine())!;
            Assert.False(parsed.Ok);
            Assert.Equal(ErrorCodes.PlanNotApproved, parsed.Error!.Code);
        }

        [Fact]
        public void Strict_args_parsing_rejects_unknown_properties()
        {
            var json = JsonSerializer.Deserialize<JsonElement>("{\"planId\":\"a\",\"sneaky\":1}");
            Assert.ThrowsAny<JsonException>(() =>
                json.Deserialize<PlanIdProbe>(JsonDefaults.StrictArgs));
        }

        private sealed class PlanIdProbe
        {
            public string PlanId { get; set; } = "";
        }
    }
}
