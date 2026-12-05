using System;
using System.Collections.Generic;
using System.Linq;
using PowerSimBuilder.Physics;
using Xunit;

namespace PowerSimBuilder.Tests.Physics
{
    /// <summary>
    /// Phase 1b tests: bus code generation + merge logic.
    /// </summary>
    public class PhysicsBusSnippetBuilderTests
    {
        // ============================================================
        // Bus declaration block
        // ============================================================
        [Fact]
        public void BusBlock_Empty_ReturnsEmpty()
        {
            var s = PhysicsSnippetBuilder.BuildBusDeclarationBlock(
                new List<string>());
            Assert.Equal("", s);
        }

        [Fact]
        public void BusBlock_Null_ReturnsEmpty()
        {
            var s = PhysicsSnippetBuilder.BuildBusDeclarationBlock(null);
            Assert.Equal("", s);
        }

        [Fact]
        public void BusBlock_SingleVariable_ContainsMarkerAndDict()
        {
            var s = PhysicsSnippetBuilder.BuildBusDeclarationBlock(
                new List<string> { "torque" });
            Assert.Contains(PhysicsSnippetBuilder.BusMarkerBegin, s);
            Assert.Contains(PhysicsSnippetBuilder.BusMarkerEnd, s);
            Assert.Contains("self.bus = {\"torque\": 0.0}", s);
        }

        [Fact]
        public void BusBlock_MultipleVariables_SortedDeterministic()
        {
            var s = PhysicsSnippetBuilder.BuildBusDeclarationBlock(
                new List<string> { "zeta", "alpha", "mu" });
            Assert.Contains("self.bus = {\"alpha\": 0.0, \"mu\": 0.0, \"zeta\": 0.0}", s);
        }

        // ============================================================
        // ExtractBusVariables
        // ============================================================
        [Fact]
        public void Extract_Empty_ReturnsEmpty()
        {
            var v = PhysicsSnippetBuilder.ExtractBusVariables(null);
            Assert.Empty(v);
            v = PhysicsSnippetBuilder.ExtractBusVariables("");
            Assert.Empty(v);
        }

        [Fact]
        public void Extract_NoBus_ReturnsEmpty()
        {
            var v = PhysicsSnippetBuilder.ExtractBusVariables(
                "def foo():\n    x = 1\n");
            Assert.Empty(v);
        }

        [Fact]
        public void Extract_WithBus_ReturnsVariables()
        {
            var v = PhysicsSnippetBuilder.ExtractBusVariables(
                "self.bus = {\"torque\": 0.0, \"angle\": 0.0}\n");
            Assert.Equal(2, v.Count);
            Assert.Contains("torque", v);
            Assert.Contains("angle", v);
        }

        // ============================================================
        // RemoveBusBlock
        // ============================================================
        [Fact]
        public void Remove_NoBlock_NoChange()
        {
            var code = "x = 1\ny = 2\n";
            Assert.Equal(code, PhysicsSnippetBuilder.RemoveBusBlock(code));
        }

        [Fact]
        public void Remove_WithBlock_RemovesMarkers()
        {
            var code =
                "before\n" +
                "        # === physics bus (auto-inserted) ===\n" +
                "        self.bus = {\"torque\": 0.0}\n" +
                "        # === /physics bus ===\n" +
                "after\n";
            var result = PhysicsSnippetBuilder.RemoveBusBlock(code);
            Assert.DoesNotContain("physics bus", result);
            Assert.DoesNotContain("self.bus", result);
            Assert.Contains("before", result);
            Assert.Contains("after", result);
        }

        // ============================================================
        // BuildUpdateBlock with bus mapping
        // ============================================================
        private static FmuInfo MakeInfo(
            List<string> inputs, List<string> outputs,
            Dictionary<string, string>? inTypes = null,
            Dictionary<string, string>? outTypes = null)
        {
            return new FmuInfo(
                ModelName: "TestModel",
                FmiVersion: "2.0",
                FmiType: "CoSimulation",
                Inputs: inputs,
                Outputs: outputs,
                Parameters: new List<FmuParameter>(),
                Timing: null,
                InputTypes: inTypes ?? new Dictionary<string, string>(),
                OutputTypes: outTypes ?? new Dictionary<string, string>());
        }

        [Fact]
        public void Update_BusInput_UsesBusGet()
        {
            var info = MakeInfo(
                inputs: new List<string> { "torque_in" },
                outputs: new List<string>(),
                inTypes: new Dictionary<string, string> { ["torque_in"] = "Real" });
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["torque_in"] = "torque" });

            var code = PhysicsSnippetBuilder.BuildUpdateBlock(info, mapping: mapping);
            Assert.Contains("self.bus.get(\"torque\", 0.0)", code);
            Assert.DoesNotContain("self.inputs.get(\"torque_in\"", code);
        }

        [Fact]
        public void Update_BusOutput_UsesBusSet()
        {
            var info = MakeInfo(
                inputs: new List<string>(),
                outputs: new List<string> { "torque" },
                outTypes: new Dictionary<string, string> { ["torque"] = "Real" });
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                OutputBus: new Dictionary<string, string> { ["torque"] = "torque" });

            var code = PhysicsSnippetBuilder.BuildUpdateBlock(info, mapping: mapping);
            Assert.Contains("self.bus[\"torque\"] = float(", code);
            Assert.DoesNotContain("self.outputs[\"torque\"]", code);
        }

        [Fact]
        public void Update_DualOutput_BothAssignments()
        {
            var info = MakeInfo(
                inputs: new List<string>(),
                outputs: new List<string> { "angle" },
                outTypes: new Dictionary<string, string> { ["angle"] = "Real" });
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string> { ["angle"] = "angle" },
                OutputBus: new Dictionary<string, string> { ["angle"] = "angle" });

            var code = PhysicsSnippetBuilder.BuildUpdateBlock(info, mapping: mapping);
            Assert.Contains(
                "self.outputs[\"angle\"] = self.bus[\"angle\"] = float(",
                code);
        }

        [Fact]
        public void Update_NoBusMapping_BackwardCompat()
        {
            var info = MakeInfo(
                inputs: new List<string> { "u" },
                outputs: new List<string> { "y" },
                inTypes: new Dictionary<string, string> { ["u"] = "Real" },
                outTypes: new Dictionary<string, string> { ["y"] = "Real" });

            var code = PhysicsSnippetBuilder.BuildUpdateBlock(info, mapping: null);
            Assert.Contains("self.inputs.get(\"u\"", code);
            Assert.Contains("self.outputs[\"y\"] = float(", code);
            Assert.DoesNotContain("self.bus", code);
        }
    }
}