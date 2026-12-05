using System;
using System.Collections.Generic;
using System.IO;
using PowerSimBuilder.Physics;
using Xunit;

namespace PowerSimBuilder.Tests.Physics
{
    /// <summary>
    /// Phase 1a tests: PhysicsPortMapping bus extension + YAML parsing.
    /// </summary>
    public class PhysicsBusMappingTests : IDisposable
    {
        private readonly List<string> _tempFiles = new();

        public void Dispose()
        {
            foreach (var f in _tempFiles)
                try { File.Delete(f); } catch { }
        }

        private string WriteYaml(string content)
        {
            var p = Path.Combine(Path.GetTempPath(),
                "psb_yaml_" + Guid.NewGuid().ToString("N") + ".yaml");
            File.WriteAllText(p, content);
            _tempFiles.Add(p);
            return p;
        }

        // ============================================================
        // Backward compat: 2-arg constructor still works
        // ============================================================
        [Fact]
        public void Bus_TwoArgConstructor_Works()
        {
            var m = new PhysicsPortMapping(
                new Dictionary<string, string> { ["u_d"] = "voltage_d" },
                new Dictionary<string, string> { ["angle"] = "angle" });

            Assert.Equal("voltage_d", m.ComponentPortFor("u_d"));
            Assert.Equal("angle", m.ComponentOutputFor("angle"));
            Assert.Null(m.InputBus);
            Assert.Null(m.OutputBus);
            Assert.False(m.HasAnyBus);
            Assert.Empty(m.AllBusVariables);
        }

        [Fact]
        public void Bus_Identity_NoBus()
        {
            var m = PhysicsPortMapping.Identity;
            Assert.False(m.HasAnyBus);
            Assert.Null(m.BusForInput("x"));
            Assert.Null(m.BusForOutput("x"));
            Assert.False(m.IsDualOutput("x"));
        }

        // ============================================================
        // Bus helpers
        // ============================================================
        [Fact]
        public void Bus_BusForInput_ReturnsValue()
        {
            var m = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                new Dictionary<string, string> { ["torque_in"] = "torque" });
            Assert.Equal("torque", m.BusForInput("torque_in"));
            Assert.Null(m.BusForInput("other"));
        }

        [Fact]
        public void Bus_BusForOutput_ReturnsValue()
        {
            var m = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                null,
                new Dictionary<string, string> { ["torque"] = "torque" });
            Assert.Equal("torque", m.BusForOutput("torque"));
            Assert.Null(m.BusForOutput("other"));
        }

        [Fact]
        public void Bus_IsDualOutput_TrueWhenBothPortAndBus()
        {
            var m = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string> { ["angle"] = "angle" },
                null,
                new Dictionary<string, string> { ["angle"] = "angle" });
            Assert.True(m.IsDualOutput("angle"));
        }

        [Fact]
        public void Bus_IsDualOutput_FalseWhenOnlyPort()
        {
            var m = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string> { ["angle"] = "angle" });
            Assert.False(m.IsDualOutput("angle"));
        }

        [Fact]
        public void Bus_IsDualOutput_FalseWhenOnlyBus()
        {
            var m = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                null,
                new Dictionary<string, string> { ["angle"] = "angle" });
            Assert.False(m.IsDualOutput("angle"));
        }

        [Fact]
        public void Bus_AllBusVariables_DistinctSorted()
        {
            var m = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                new Dictionary<string, string> { ["a"] = "zeta", ["b"] = "alpha" },
                new Dictionary<string, string> { ["c"] = "alpha", ["d"] = "mu" });
            var vars = m.AllBusVariables;
            Assert.Equal(new[] { "alpha", "mu", "zeta" }, vars);
        }

        // ============================================================
        // YAML parsing
        // ============================================================
        [Fact]
        public void Bus_Yaml_ParsesInputAndOutputBus()
        {
            var yaml = WriteYaml(
                "interface:\n" +
                "  inputs:\n" +
                "    u_d: voltage_d\n" +
                "  outputs:\n" +
                "    angle: angle\n" +
                "  input_bus:\n" +
                "    torque_in: torque\n" +
                "  output_bus:\n" +
                "    torque: torque\n");

            var m = ModelYaml.ReadPortMapping(yaml);
            Assert.Equal("voltage_d", m.ComponentPortFor("u_d"));
            Assert.Equal("torque", m.BusForInput("torque_in"));
            Assert.Equal("torque", m.BusForOutput("torque"));
        }

        [Fact]
        public void Bus_Yaml_NoBusKeys_BackwardCompat()
        {
            var yaml = WriteYaml(
                "interface:\n" +
                "  inputs:\n" +
                "    u_d: voltage_d\n" +
                "  outputs:\n" +
                "    angle: angle\n");

            var m = ModelYaml.ReadPortMapping(yaml);
            Assert.Null(m.InputBus);
            Assert.Null(m.OutputBus);
            Assert.False(m.HasAnyBus);
        }

        [Fact]
        public void Bus_Yaml_EmptyInputBus_ReturnsNull()
        {
            var yaml = WriteYaml(
                "interface:\n" +
                "  input_bus:\n" +
                "  output_bus:\n");

            var m = ModelYaml.ReadPortMapping(yaml);
            Assert.Null(m.InputBus);
            Assert.Null(m.OutputBus);
        }

        [Fact]
        public void Bus_Yaml_MissingFile_ReturnsIdentity()
        {
            var m = ModelYaml.ReadPortMapping("/nonexistent/model.yaml");
            Assert.Same(PhysicsPortMapping.Identity, m);
        }

        [Fact]
        public void Bus_Yaml_DualOutput_Detected()
        {
            var yaml = WriteYaml(
                "interface:\n" +
                "  outputs:\n" +
                "    angle: angle\n" +
                "  output_bus:\n" +
                "    angle: angle\n");

            var m = ModelYaml.ReadPortMapping(yaml);
            Assert.True(m.IsDualOutput("angle"));
            Assert.Single(m.AllBusVariables);
            Assert.Equal("angle", m.AllBusVariables[0]);
        }
    }
}