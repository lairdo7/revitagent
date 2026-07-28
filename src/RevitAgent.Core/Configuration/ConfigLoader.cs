using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using RevitAgent.Contracts;
using RevitAgent.Core.Logging;

namespace RevitAgent.Core.Configuration
{
    /// <summary>
    /// Loads and merges machine + user configuration.
    /// Security rule: the machine file is a ceiling — the user file can only lower
    /// privileges (mode, limits, tools), never raise them (threat model T6).
    /// </summary>
    public sealed class ConfigLoader
    {
        public const string MachineConfigFileName = "config.json";
        public const string UserConfigFileName = "config.user.json";

        public static string DefaultMachineDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RevitAgent");

        public static string DefaultUserDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitAgent");

        private readonly IAgentLogger _logger;

        public ConfigLoader(IAgentLogger logger) => _logger = logger;

        /// <summary>Loads from the default locations.</summary>
        public LoadedConfig Load() =>
            Load(Path.Combine(DefaultMachineDirectory, MachineConfigFileName),
                 Path.Combine(DefaultUserDirectory, UserConfigFileName));

        /// <summary>Loads from explicit paths (test seam).</summary>
        public LoadedConfig Load(string machinePath, string userPath)
        {
            var machine = ReadFile(machinePath);
            var user = ReadFile(userPath);
            var effective = Merge(machine, user);
            return new LoadedConfig(effective, machine, user != null);
        }

        /// <summary>
        /// Merge rules (machine wins on the safe side):
        ///  - PermissionMode: min(machine, user)
        ///  - WritesEnabled: machine AND user
        ///  - Limits: min(machine, user)
        ///  - AllowedWriteTools: intersection when both set; the non-null one otherwise
        ///  - DisabledTools: union
        ///  - Non-security keys (logging, timeouts, data dir): user wins when present.
        /// </summary>
        public static AgentConfig Merge(AgentConfig? machine, AgentConfig? user)
        {
            if (machine == null && user == null) return new AgentConfig();
            if (machine == null) return Clamp(user!, new AgentConfig());
            if (user == null) return machine;
            return Clamp(user, machine);
        }

        private static AgentConfig Clamp(AgentConfig requested, AgentConfig ceiling)
        {
            var result = new AgentConfig
            {
                SchemaVersion = ceiling.SchemaVersion,
                PermissionMode = (PermissionMode)Math.Min((int)requested.PermissionMode, (int)ceiling.PermissionMode),
                WritesEnabled = ceiling.WritesEnabled && requested.WritesEnabled,
                MaxElementsPerOperation = Math.Min(requested.MaxElementsPerOperation, ceiling.MaxElementsPerOperation),
                LargeOperationThreshold = Math.Min(requested.LargeOperationThreshold, ceiling.LargeOperationThreshold),
                PlanExpiryMinutes = Math.Min(requested.PlanExpiryMinutes, ceiling.PlanExpiryMinutes),
                DataPolicy = (DataPolicy)Math.Min((int)requested.DataPolicy, (int)ceiling.DataPolicy),
                LogLevel = requested.LogLevel,
                DataDirectory = requested.DataDirectory ?? ceiling.DataDirectory,
                MaxQueueDepth = Math.Min(requested.MaxQueueDepth, ceiling.MaxQueueDepth),
                ReadTimeoutMs = requested.ReadTimeoutMs,
                ExecuteTimeoutMs = requested.ExecuteTimeoutMs,
            };

            if (ceiling.AllowedWriteTools == null)
            {
                result.AllowedWriteTools = requested.AllowedWriteTools;
            }
            else if (requested.AllowedWriteTools == null)
            {
                result.AllowedWriteTools = new List<string>(ceiling.AllowedWriteTools);
            }
            else
            {
                var intersection = new List<string>();
                foreach (var tool in requested.AllowedWriteTools)
                {
                    if (ceiling.AllowedWriteTools.Contains(tool)) intersection.Add(tool);
                }
                result.AllowedWriteTools = intersection;
            }

            var disabled = new HashSet<string>(ceiling.DisabledTools);
            disabled.UnionWith(requested.DisabledTools);
            result.DisabledTools = new List<string>(disabled);
            return result;
        }

        private AgentConfig? ReadFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<AgentConfig>(json, JsonDefaults.Wire);
            }
            catch (Exception ex)
            {
                // A malformed config must fail SAFE: treat it as absent (defaults = Preview mode).
                _logger.Error($"Failed to read config '{path}'; using safe defaults.", ex);
                return null;
            }
        }
    }

    /// <summary>Effective config plus provenance flags (shown on the diagnostics pane).</summary>
    public sealed class LoadedConfig
    {
        public AgentConfig Effective { get; }
        /// <summary>The raw machine config (ceiling), null when no machine file exists.</summary>
        public AgentConfig? MachineCeiling { get; }
        public bool UserFilePresent { get; }

        public LoadedConfig(AgentConfig effective, AgentConfig? machineCeiling, bool userFilePresent)
        {
            Effective = effective;
            MachineCeiling = machineCeiling;
            UserFilePresent = userFilePresent;
        }
    }
}
