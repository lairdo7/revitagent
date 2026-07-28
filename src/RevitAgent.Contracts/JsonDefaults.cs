using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevitAgent.Contracts
{
    /// <summary>Shared serializer settings for every layer (MCP results, pipe frames, audit).</summary>
    public static class JsonDefaults
    {
        /// <summary>Lenient options for wire frames: unknown properties are ignored (additive protocol evolution).</summary>
        public static readonly JsonSerializerOptions Wire = Create(strict: false);

        /// <summary>Strict options for tool arguments: unknown properties are rejected with INVALID_INPUT.</summary>
        public static readonly JsonSerializerOptions StrictArgs = Create(strict: true);

        private static JsonSerializerOptions Create(bool strict)
        {
            var o = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                WriteIndented = false,
            };
            o.Converters.Add(new JsonStringEnumConverter());
            if (strict)
            {
                o.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            }
            return o;
        }
    }
}
