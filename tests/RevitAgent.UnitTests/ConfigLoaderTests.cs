using System.Collections.Generic;
using RevitAgent.Contracts;
using RevitAgent.Core.Configuration;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class ConfigLoaderTests
    {
        [Fact]
        public void Defaults_are_safe_when_no_files_exist()
        {
            var merged = ConfigLoader.Merge(null, null);
            Assert.Equal(PermissionMode.Preview, merged.PermissionMode);
            Assert.Equal(DataPolicy.MetadataOnly, merged.DataPolicy);
            Assert.True(merged.WritesEnabled);
            Assert.Equal(200, merged.MaxElementsPerOperation);
        }

        [Fact]
        public void User_cannot_raise_mode_above_machine_ceiling()
        {
            var machine = new AgentConfig { PermissionMode = PermissionMode.Preview };
            var user = new AgentConfig { PermissionMode = PermissionMode.Administrator };
            Assert.Equal(PermissionMode.Preview, ConfigLoader.Merge(machine, user).PermissionMode);
        }

        [Fact]
        public void User_can_lower_mode()
        {
            var machine = new AgentConfig { PermissionMode = PermissionMode.StandardEdit };
            var user = new AgentConfig { PermissionMode = PermissionMode.ReadOnly };
            Assert.Equal(PermissionMode.ReadOnly, ConfigLoader.Merge(machine, user).PermissionMode);
        }

        [Fact]
        public void Machine_kill_switch_wins()
        {
            var machine = new AgentConfig { WritesEnabled = false };
            var user = new AgentConfig { WritesEnabled = true };
            Assert.False(ConfigLoader.Merge(machine, user).WritesEnabled);
        }

        [Fact]
        public void Element_limit_is_the_minimum_of_both_layers()
        {
            var machine = new AgentConfig { MaxElementsPerOperation = 100 };
            var user = new AgentConfig { MaxElementsPerOperation = 5000 };
            Assert.Equal(100, ConfigLoader.Merge(machine, user).MaxElementsPerOperation);
        }

        [Fact]
        public void Write_tool_allowlist_intersects()
        {
            var machine = new AgentConfig { AllowedWriteTools = new List<string> { "a", "b" } };
            var user = new AgentConfig { AllowedWriteTools = new List<string> { "b", "c" } };
            var merged = ConfigLoader.Merge(machine, user);
            Assert.Equal(new List<string> { "b" }, merged.AllowedWriteTools);
        }

        [Fact]
        public void Machine_allowlist_applies_when_user_has_none()
        {
            var machine = new AgentConfig { AllowedWriteTools = new List<string> { "a" } };
            var merged = ConfigLoader.Merge(machine, new AgentConfig());
            Assert.Equal(new List<string> { "a" }, merged.AllowedWriteTools);
        }

        [Fact]
        public void Disabled_tools_union()
        {
            var machine = new AgentConfig { DisabledTools = new List<string> { "x" } };
            var user = new AgentConfig { DisabledTools = new List<string> { "y" } };
            var merged = ConfigLoader.Merge(machine, user);
            Assert.Contains("x", merged.DisabledTools);
            Assert.Contains("y", merged.DisabledTools);
        }

        [Fact]
        public void Data_policy_cannot_be_widened_by_the_user()
        {
            var machine = new AgentConfig { DataPolicy = DataPolicy.MetadataOnly };
            var user = new AgentConfig { DataPolicy = DataPolicy.Full };
            Assert.Equal(DataPolicy.MetadataOnly, ConfigLoader.Merge(machine, user).DataPolicy);
        }
    }
}
