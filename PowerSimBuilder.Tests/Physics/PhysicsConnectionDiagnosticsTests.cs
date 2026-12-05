using System;
using System.Linq;
using PowerSimBuilder.ComponentEdit;
using Xunit;

namespace PowerSimBuilder.Tests.Physics
{
    public class PhysicsConnectionDiagnosticsTests
    {
        private const string SampleComponentCode = @"
class FirstOrderLag(Component):
    def __init__(self, comp_id, comp_type=""FirstOrderLag""):
        super().__init__(comp_id, comp_type)
        self.parameters = {""time_constant"": 1.0}
        self.inputs = {""input"": 0.0}
        self.outputs = {""output"": 0.0}

    def update(self, t, dt, sim_data):
        pass
";

        private const string PhysicsBlockUpdate = @"
        # === physics: Dahlquist (auto-inserted in update) ===
        self.dahlquist.set(""k"", float(self.inputs.get(""k"", 0.0)))
        if abs(dt - 0.001) > 1e-9:
            import warnings
            warnings.warn(""FMU step size mismatch"")
        self.dahlquist.doStep(self._dahlquist_time, dt)
        self._dahlquist_time += dt
        self.outputs[""x""] = float(self.dahlquist.get(""x""))
        # === /physics: Dahlquist ===
";

        [Fact]
        public void Analyze_EmptyCode_ReturnsEmpty()
        {
            var diags = PhysicsConnectionDiagnostics.Analyze("");
            Assert.Empty(diags);
        }

        [Fact]
        public void Analyze_NullCode_ReturnsEmpty()
        {
            var diags = PhysicsConnectionDiagnostics.Analyze(null);
            Assert.Empty(diags);
        }

        [Fact]
        public void Analyze_NoPhysicsBlocks_ReturnsEmpty()
        {
            var diags = PhysicsConnectionDiagnostics.Analyze(SampleComponentCode);
            Assert.Empty(diags);
        }

        [Fact]
        public void Analyze_MatchingPorts_NoWarnings()
        {
            var code = SampleComponentCode.Replace("pass", @"
        # === physics: TestModel (auto-inserted in update) ===
        self.testmodel.set(""input"", float(self.inputs.get(""input"", 0.0)))
        self.testmodel.doStep(0, dt)
        self.outputs[""output""] = float(self.testmodel.get(""output""))
        # === /physics: TestModel ===
");
            var diags = PhysicsConnectionDiagnostics.Analyze(code);
            Assert.Empty(diags);
        }

        [Fact]
        public void Analyze_UnconnectedInput_Warning()
        {
            var code = SampleComponentCode.Replace("pass", PhysicsBlockUpdate);
            var diags = PhysicsConnectionDiagnostics.Analyze(code);

            var inputWarning = diags.FirstOrDefault(d => d.Message.Contains("Input 'k'"));
            Assert.NotNull(inputWarning);
            Assert.Equal("warning", inputWarning.Severity);
            Assert.Equal("Dahlquist", inputWarning.ModelName);
        }

        [Fact]
        public void Analyze_UnconnectedOutput_Warning()
        {
            var code = SampleComponentCode.Replace("pass", PhysicsBlockUpdate);
            var diags = PhysicsConnectionDiagnostics.Analyze(code);

            var outputWarning = diags.FirstOrDefault(d => d.Message.Contains("Output 'x'"));
            Assert.NotNull(outputWarning);
            Assert.Equal("warning", outputWarning.Severity);
            Assert.Equal("Dahlquist", outputWarning.ModelName);
        }

        [Fact]
        public void Analyze_MultipleBlocks_AllChecked()
        {
            var code = SampleComponentCode.Replace("pass", PhysicsBlockUpdate + @"
        # === physics: SecondModel (auto-inserted in update) ===
        self.secondmodel.set(""speed"", float(self.inputs.get(""speed"", 0.0)))
        self.outputs[""torque""] = float(self.secondmodel.get(""torque""))
        # === /physics: SecondModel ===
");
            var diags = PhysicsConnectionDiagnostics.Analyze(code);

            Assert.Contains(diags, d => d.Message.Contains("Input 'k'"));
            Assert.Contains(diags, d => d.Message.Contains("Input 'speed'"));
            Assert.Contains(diags, d => d.ModelName == "Dahlquist");
            Assert.Contains(diags, d => d.ModelName == "SecondModel");
        }

        [Fact]
        public void Analyze_AllPortsMatch_NoWarnings()
        {
            var code = @"
class Dahlquist(Component):
    def __init__(self, comp_id):
        super().__init__(comp_id)
        self.inputs = {""k"": 0.0}
        self.outputs = {""x"": 0.0}

    def update(self, t, dt, sim_data):
" + PhysicsBlockUpdate;

            var diags = PhysicsConnectionDiagnostics.Analyze(code);
            Assert.Empty(diags);
        }
    }
}
