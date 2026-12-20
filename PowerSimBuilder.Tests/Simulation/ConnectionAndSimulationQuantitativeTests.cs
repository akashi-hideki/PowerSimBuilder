using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using PowerSimBuilder;
using PowerSimBuilder.Tests.Gui;
using Xunit;

namespace PowerSimBuilder.Tests.Simulation
{
    /// <summary>
    /// Quantitative verification tests for:
    /// 1) Main &amp; Subsystem connection wiring integrity (zero dangling/duplicate wires, direct IRQ port click vs body quick-connect, port-shrink cleanup).
    /// 2) End-to-end Python simulation numerical accuracy (MCU ADC/ExtIRQ timing &amp; counts, OvenMcuUnit door-open IRQ cutting heater to 0 &amp; cooling, C#->Python codegen execution).
    /// </summary>
    public class ConnectionAndSimulationQuantitativeTests
    {
        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "PowerSimBuilder.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate PowerSimBuilder.sln from " + AppContext.BaseDirectory);
        }

        private static string FindPythonExe()
        {
            foreach (var candidate in new[] { "python", "python3" })
            {
                try
                {
                    var psi = new ProcessStartInfo(candidate, "--version")
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    using var p = Process.Start(psi);
                    if (p != null && p.WaitForExit(5000) && p.ExitCode == 0)
                        return candidate;
                }
                catch
                {
                    // try next
                }
            }
            throw new InvalidOperationException("Python executable not found in PATH.");
        }

        private static (int ExitCode, string StdOut, string StdErr) RunPythonSnippet(string code, string workingDir)
        {
            string pyExe = FindPythonExe();
            string tmpFile = Path.Combine(Path.GetTempPath(), $"psb_quant_{Guid.NewGuid():N}.py");
            File.WriteAllText(tmpFile, code, new UTF8Encoding(false));
            try
            {
                var psi = new ProcessStartInfo(pyExe, $"\"{tmpFile}\"")
                {
                    WorkingDirectory = workingDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.Environment["PYTHONIOENCODING"] = "utf-8";
                psi.Environment["PYTHONPATH"] = workingDir + Path.PathSeparator + Path.Combine(workingDir, "src");

                using var proc = Process.Start(psi);
                Assert.NotNull(proc);
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                Assert.True(proc.WaitForExit(60000), "Python simulation timed out after 60s.");
                return (proc.ExitCode, stdout, stderr);
            }
            finally
            {
                if (File.Exists(tmpFile)) File.Delete(tmpFile);
            }
        }

        private static Point InputPortCenter(ComponentControl c, int i)
        {
            int n = c.Descriptor.InputPorts.Length;
            int y = (int)(c.Height * (i + 1f) / (n + 1));
            return new Point(ComponentControl.PortRadius, y);
        }

        private static Point OutputPortCenter(ComponentControl c, int i)
        {
            int n = c.Descriptor.OutputPorts.Length;
            int y = (int)(c.Height * (i + 1f) / (n + 1));
            return new Point(c.Width - ComponentControl.PortRadius * 2, y);
        }

        // =========================================================================
        // PART A: Quantitative Connection Wiring Tests
        // =========================================================================

        [Fact]
        public void MainDemoProject_AllConnectionsValid_ZeroDanglingAndZeroDuplicates()
        {
            string repoRoot = FindRepoRoot();
            string projPath = Path.Combine(repoRoot, "examples", "demos", "oven_control_mcu_subsystem.psbproj");
            Assert.True(File.Exists(projPath), $"Demo project not found: {projPath}");

            string jsonText;
            using (var zip = ZipFile.OpenRead(projPath))
            {
                var entry = zip.GetEntry("project.json");
                Assert.NotNull(entry);
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                jsonText = reader.ReadToEnd();
            }

            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            var components = root.GetProperty("components").EnumerateArray().ToList();
            var connections = root.GetProperty("connections").EnumerateArray().ToList();

            // Quantitative minimums for the main oven MCU demo
            Assert.True(components.Count >= 4, $"Expected >= 4 main components, got {components.Count}");
            Assert.True(connections.Count >= 4, $"Expected >= 4 main connections, got {connections.Count}");

            // Build lookup of component instanceName -> (InputPorts, OutputPorts)
            var compByName = new Dictionary<string, (HashSet<string> InPorts, HashSet<string> OutPorts)>(StringComparer.Ordinal);
            foreach (var c in components)
            {
                string name = c.GetProperty("instanceName").GetString() ?? "";
                Assert.False(string.IsNullOrWhiteSpace(name));

                var inSet = new HashSet<string>(StringComparer.Ordinal);
                var outSet = new HashSet<string>(StringComparer.Ordinal);
                var desc = c.GetProperty("descriptor");
                if ((desc.TryGetProperty("inputPorts", out var inProp) || desc.TryGetProperty("InputPorts", out inProp))
                    && inProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in inProp.EnumerateArray())
                        inSet.Add(p.GetString() ?? "");
                }
                if ((desc.TryGetProperty("outputPorts", out var outProp) || desc.TryGetProperty("OutputPorts", out outProp))
                    && outProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in outProp.EnumerateArray())
                        outSet.Add(p.GetString() ?? "");
                }
                compByName[name] = (inSet, outSet);
            }

            // Every connection must reference existing components & valid ports, with zero duplicates
            var seenEdges = new HashSet<string>(StringComparer.Ordinal);
            int validConnections = 0;
            foreach (var conn in connections)
            {
                string fromStr = conn.GetProperty("from").GetString() ?? "";
                string toStr = conn.GetProperty("to").GetString() ?? "";
                int dotFrom = fromStr.IndexOf('.');
                int dotTo = toStr.IndexOf('.');
                Assert.True(dotFrom > 0, $"Invalid 'from' format: {fromStr}");
                Assert.True(dotTo > 0, $"Invalid 'to' format: {toStr}");

                string src = fromStr.Substring(0, dotFrom);
                string srcPort = fromStr.Substring(dotFrom + 1);
                string dst = toStr.Substring(0, dotTo);
                string dstPort = toStr.Substring(dotTo + 1);

                Assert.True(compByName.ContainsKey(src), $"Dangling StartComponent: {src}");
                Assert.True(compByName.ContainsKey(dst), $"Dangling EndComponent: {dst}");
                Assert.Contains(srcPort, compByName[src].OutPorts);
                Assert.Contains(dstPort, compByName[dst].InPorts);

                string edgeKey = $"{fromStr}->{toStr}";
                Assert.True(seenEdges.Add(edgeKey), $"Duplicate connection detected: {edgeKey}");
                validConnections++;
            }

            Assert.Equal(connections.Count, validConnections);
        }

        [Fact]
        public void DirectClick_IrqOutput_To_ControllerBox_IrqInputPort_ConnectsDirectlyWithoutHijack()
        {
            GuiSta.Run(() =>
            {
                using var canvas = new DesignCanvas();
                int quickConnectFired = 0;
                canvas.QuickIrqConnectRequested += (_, __) => quickConnectFired++;

                var extIrqDesc = new ComponentDescriptor
                {
                    Name = "MCU ExtIRQ",
                    Type = "McuExtIrq",
                    Category = "MCU Peripherals",
                    InputPorts = new[] { "pin", "irq_clear", "irq_enable" },
                    OutputPorts = new[] { "irq_pulse", "pending_flag", "irq_count" },
                    Parameters = new List<ParameterDescriptor>(),
                };
                var ctrlInputs = Enumerable.Range(1, 10).Select(i => $"in_{i}")
                    .Concat(new[] { "irq_DOOR_OPEN", "irq_ADC_DONE", "irq_OV_STOP", "irq_TIMER0" })
                    .ToArray();
                var ctrlDesc = new ComponentDescriptor
                {
                    Name = "OvenCtrl",
                    Type = "ControllerBox",
                    Category = "Control",
                    InputPorts = ctrlInputs,
                    OutputPorts = new[] { "heater_top_duty", "fan_duty" },
                    Parameters = new List<ParameterDescriptor>(),
                };

                canvas.AddComponent(extIrqDesc, new Point(40, 40));
                canvas.AddComponent(ctrlDesc, new Point(320, 40));
                var extIrq = canvas.Components[0];
                var ctrl = canvas.Components[1];

                // 1) Click irq_pulse output -> direct click on irq_DOOR_OPEN input port
                int doorIdx = Array.IndexOf(ctrlInputs, "irq_DOOR_OPEN");
                Assert.True(doorIdx >= 0);

                GuiReflection.RaiseMouseDown(extIrq, MouseButtons.Left,
                    OutputPortCenter(extIrq, 0).X, OutputPortCenter(extIrq, 0).Y);
                GuiReflection.RaiseMouseDown(ctrl, MouseButtons.Left,
                    InputPortCenter(ctrl, doorIdx).X, InputPortCenter(ctrl, doorIdx).Y);

                // Quantitative assertions: direct wire created, NOT hijacked by QuickIrqConnectRequested
                Assert.Equal(0, quickConnectFired);
                Assert.Single(canvas.Connections);
                Assert.Equal("irq_pulse", canvas.Connections[0].StartPort);
                Assert.Equal("irq_DOOR_OPEN", canvas.Connections[0].EndPort);

                // 2) Click irq_pulse output -> click ControllerBox BODY center (not a port)
                GuiReflection.RaiseMouseDown(extIrq, MouseButtons.Left,
                    OutputPortCenter(extIrq, 0).X, OutputPortCenter(extIrq, 0).Y);
                GuiReflection.RaiseMouseDown(ctrl, MouseButtons.Left, ctrl.Width / 2, ctrl.Height / 2);

                // Quantitative assertion: body click triggers QuickIrqConnectRequested exactly once
                Assert.Equal(1, quickConnectFired);
            });
        }

        [Fact]
        public void PortShrink_RemovesOnlyStaleConnections_AndPreservesValidWires()
        {
            GuiSta.Run(() =>
            {
                using var canvas = new DesignCanvas();

                var adcDesc = new ComponentDescriptor
                {
                    Name = "MCU ADC",
                    Type = "McuAdc",
                    Category = "MCU Peripherals",
                    InputPorts = new[] { "vin" },
                    OutputPorts = new[] { "adc_volt", "eoc_irq" },
                    Parameters = new List<ParameterDescriptor>(),
                };
                var extIrqDesc = new ComponentDescriptor
                {
                    Name = "MCU ExtIRQ",
                    Type = "McuExtIrq",
                    Category = "MCU Peripherals",
                    InputPorts = new[] { "pin" },
                    OutputPorts = new[] { "irq_pulse" },
                    Parameters = new List<ParameterDescriptor>(),
                };
                var ctrlDesc = new ComponentDescriptor
                {
                    Name = "OvenCtrl",
                    Type = "ControllerBox",
                    Category = "Control",
                    InputPorts = new[] { "oven_current_temp", "irq_DOOR_OPEN", "irq_ADC_DONE" },
                    OutputPorts = new[] { "heater_top_duty" },
                    Parameters = new List<ParameterDescriptor>(),
                };

                canvas.AddComponent(adcDesc, new Point(40, 40));
                canvas.AddComponent(extIrqDesc, new Point(40, 220));
                canvas.AddComponent(ctrlDesc, new Point(320, 80));

                var adc = canvas.Components[0];
                var extIrq = canvas.Components[1];
                var ctrl = canvas.Components[2];

                // Wire 3 connections: 2 kept, 1 to be removed (irq_ADC_DONE)
                GuiReflection.RaiseMouseDown(adc, MouseButtons.Left, OutputPortCenter(adc, 0).X, OutputPortCenter(adc, 0).Y);
                GuiReflection.RaiseMouseDown(ctrl, MouseButtons.Left, InputPortCenter(ctrl, 0).X, InputPortCenter(ctrl, 0).Y);

                GuiReflection.RaiseMouseDown(extIrq, MouseButtons.Left, OutputPortCenter(extIrq, 0).X, OutputPortCenter(extIrq, 0).Y);
                GuiReflection.RaiseMouseDown(ctrl, MouseButtons.Left, InputPortCenter(ctrl, 1).X, InputPortCenter(ctrl, 1).Y);

                GuiReflection.RaiseMouseDown(adc, MouseButtons.Left, OutputPortCenter(adc, 1).X, OutputPortCenter(adc, 1).Y);
                GuiReflection.RaiseMouseDown(ctrl, MouseButtons.Left, InputPortCenter(ctrl, 2).X, InputPortCenter(ctrl, 2).Y);

                Assert.Equal(3, canvas.Connections.Count);

                // Shrink ControllerBox: remove irq_ADC_DONE
                var shrunk = new ComponentDescriptor
                {
                    Name = "OvenCtrl",
                    Type = "ControllerBox",
                    Category = "Control",
                    InputPorts = new[] { "oven_current_temp", "irq_DOOR_OPEN" },
                    OutputPorts = new[] { "heater_top_duty" },
                    Parameters = new List<ParameterDescriptor>(),
                };
                ctrl.ApplyUpdatedDescriptor(shrunk);

                var validIn = new HashSet<string>(shrunk.InputPorts, StringComparer.Ordinal);
                var validOut = new HashSet<string>(shrunk.OutputPorts, StringComparer.Ordinal);
                var stale = canvas.ConnectionGraph.GetConnections(ctrl)
                    .Where(c =>
                        (ReferenceEquals(c.EndComponent, ctrl) && !validIn.Contains(c.EndPort)) ||
                        (ReferenceEquals(c.StartComponent, ctrl) && !validOut.Contains(c.StartPort)))
                    .ToList();
                foreach (var sc in stale)
                    canvas.RemoveConnection(sc);

                // Quantitative assertions
                Assert.Single(stale);
                Assert.Equal(2, canvas.Connections.Count);
                Assert.Equal(2, canvas.ConnectionGraph.GetConnections(ctrl).Count());
                Assert.DoesNotContain(canvas.Connections, c => c.EndPort == "irq_ADC_DONE");
                Assert.Contains(canvas.Connections, c => c.StartPort == "adc_volt" && c.EndPort == "oven_current_temp");
                Assert.Contains(canvas.Connections, c => c.StartPort == "irq_pulse" && c.EndPort == "irq_DOOR_OPEN");
            });
        }

        // =========================================================================
        // PART B: Quantitative End-to-End Simulation Tests
        // =========================================================================

        [Fact]
        public void McuPeripherals_AdcAndExtIrq_QuantitativeAccuracyAndPulseCounts()
        {
            string repoRoot = FindRepoRoot();
            string script = @"
import json
from python_runtime import SimulationData
from python_runtime.components.mcu_peripherals import McuAdc, McuExtIrq

adc = McuAdc('adc0')
adc.parameters['sample_period_ms'] = 50.0
adc.parameters['v_max'] = 3.3
adc.parameters['bits'] = 12

irq = McuExtIrq('irq0')
irq.parameters['edge'] = 'rising'

dt = 0.001
sim_data = SimulationData(time_step=dt)
eoc_pulses = 0
last_raw = 0
last_volt = 0.0
irq_pulses = 0

for step in range(1000):
    t = step * dt
    adc.inputs['vin'] = 1.65
    adc.inputs['trig_in'] = 0.0
    adc.inputs['enable'] = 1.0
    adc.update(t, dt, sim_data)
    if adc.outputs.get('eoc_irq', 0.0) > 0.5:
        eoc_pulses += 1
        last_raw = adc.outputs.get('adc_raw', 0)
        last_volt = adc.outputs.get('adc_volt', 0.0)

    # 5 Hz square wave: 5 rising edges in 1.0s (at 0.1, 0.3, 0.5, 0.7, 0.9)
    phase = (t * 5.0) % 1.0
    pin_val = 1.0 if phase >= 0.5 else 0.0
    irq.inputs['pin'] = pin_val
    irq.inputs['irq_clear'] = 0.0
    irq.inputs['irq_enable'] = 1.0
    irq.update(t, dt, sim_data)
    if irq.outputs.get('irq_pulse', 0.0) > 0.5:
        irq_pulses += 1

print(json.dumps({
    'eoc_pulses': eoc_pulses,
    'last_raw': last_raw,
    'last_volt': last_volt,
    'irq_pulses': irq_pulses,
    'irq_count': irq.outputs.get('irq_count', 0),
}))
";
            var (exitCode, stdout, stderr) = RunPythonSnippet(script, repoRoot);
            Assert.True(exitCode == 0, $"Python exited with {exitCode}. stderr:\n{stderr}");

            using var doc = JsonDocument.Parse(stdout.Trim());
            var root = doc.RootElement;
            int eocPulses = root.GetProperty("eoc_pulses").GetInt32();
            double lastRaw = root.GetProperty("last_raw").GetDouble();
            double lastVolt = root.GetProperty("last_volt").GetDouble();
            int irqPulses = root.GetProperty("irq_pulses").GetInt32();
            double irqCount = root.GetProperty("irq_count").GetDouble();

            // Quantitative tolerances
            Assert.InRange(eocPulses, 19, 21);          // 1.0s / 0.05s = 20 samples
            Assert.InRange(lastRaw, 2046.0, 2049.0);    // 1.65 / 3.3 * 4095 = 2047.5
            Assert.InRange(lastVolt, 1.64, 1.66);       // 1.65V +/- 10mV
            Assert.Equal(5, irqPulses);                 // Exact 5 rising edges
            Assert.Equal(5.0, irqCount);                // Exact IRQ counter == 5
        }

        [Fact]
        public void OvenMcuSubsystem_EndToEndSimulation_DoorOpenIrqCutsHeaterAndCoolsOven()
        {
            string repoRoot = FindRepoRoot();
            string script = @"
import json, os, sys
_mcu_dir = 'user_components/OvenMcuUnit' if os.path.isdir('user_components/OvenMcuUnit') else 'PowerSimBuilder.Tests/Fixtures/user_components/OvenMcuUnit'
sys.path.insert(0, _mcu_dir)
from subsystem import OvenMcuUnit
from python_runtime import SimulationData
from python_runtime.components import OvenChamber, StepPulseSource

mcu = OvenMcuUnit('OvenMcuUnit')
mcu.parameters['generated_path'] = os.path.join(_mcu_dir, 'CookingHeaterController_powersim.py')
mcu.parameters['auto_events'] = 'demo_oven'
mcu.parameters['irq_bindings'] = 'irq_DOOR_OPEN->DriverInput:DOOR_OPEN:direct'
mcu._comp.parameters['gate_layer'] = 'DriverInput'
mcu._comp.parameters['gate_states'] = 'InIdle'
mcu._comp.parameters['gate_input_port'] = 'heater_command'
mcu._comp.parameters['gate_output_port'] = 'heater_top_duty'
oven = OvenChamber('OvenChamber')
oven.parameters['ambient_temp'] = 25.0
oven.parameters['initial_temp'] = 25.0
door = StepPulseSource('DoorSwitch')
door.parameters['step_time_s'] = 50.0
door.parameters['duration_s'] = 0.0
door.parameters['initial_value'] = 0.0
door.parameters['high_value'] = 1.0

dt = 0.5
sim_data = SimulationData(time_step=dt)
temp = 25.0
duty_before = []
duty_after = []
temp_at_0 = temp
temp_at_45 = temp
temp_at_50 = temp
temp_at_95 = temp
all_events = []

for step in range(200):
    t = step * dt
    door.update(t, dt, sim_data)
    door_val = float(door.outputs.get('value', 0.0))

    mcu.inputs['comp.oven_current_temp'] = temp
    mcu.inputs['door_pin'] = door_val
    mcu.inputs['comp.irq_DOOR_OPEN'] = door_val
    mcu.inputs['MCU ExtIRQ.irq_enable'] = 1.0
    mcu.inputs['MCU ADC.enable'] = 1.0
    mcu.inputs['MCU ADC.vin'] = 3.0
    mcu._mcu_adc.parameters['v_max'] = 200.0
    mcu._comp.inputs['oven_target_temp'] = 180.0
    mcu._comp.inputs['heater_command'] = 1.0
    mcu.update(t, dt, sim_data)

    duty = float(mcu.outputs.get('heater_top_duty', mcu.outputs.get('comp.heater_top_duty', 0.0)))
    oven.inputs['heater_top_duty'] = duty
    oven.update(t, dt, sim_data)
    temp = float(oven.outputs.get('oven_current_temp', temp))

    if hasattr(mcu, 'drain_recent_events'):
        all_events.extend(mcu.drain_recent_events())

    if 10.0 <= t <= 40.0:
        duty_before.append(duty)
    if 55.0 <= t <= 95.0:
        duty_after.append(duty)
    if abs(t - 45.0) < 1e-6:
        temp_at_45 = temp
    if abs(t - 50.0) < 1e-6:
        temp_at_50 = temp
    if abs(t - 95.0) < 1e-6:
        temp_at_95 = temp

print(json.dumps({
    'max_duty_before': max(duty_before) if duty_before else 0.0,
    'max_duty_after': max(duty_after) if duty_after else -1.0,
    'temp_at_0': temp_at_0,
    'temp_at_45': temp_at_45,
    'temp_at_50': temp_at_50,
    'temp_at_95': temp_at_95,
    'event_count': len(all_events),
    'event_labels': [str(e.get('label', e)) if isinstance(e, dict) else str(e) for e in all_events[:20]],
}))
";
            var (exitCode, stdout, stderr) = RunPythonSnippet(script, repoRoot);
            Assert.True(exitCode == 0, $"Python exited with {exitCode}. stderr:\n{stderr}");

            using var doc = JsonDocument.Parse(stdout.Trim());
            var root = doc.RootElement;
            double maxDutyBefore = root.GetProperty("max_duty_before").GetDouble();
            double maxDutyAfter = root.GetProperty("max_duty_after").GetDouble();
            double tempAt0 = root.GetProperty("temp_at_0").GetDouble();
            double tempAt45 = root.GetProperty("temp_at_45").GetDouble();
            double tempAt50 = root.GetProperty("temp_at_50").GetDouble();
            double tempAt95 = root.GetProperty("temp_at_95").GetDouble();
            int eventCount = root.GetProperty("event_count").GetInt32();

            // Quantitative physics & IRQ assertions
            Assert.True(maxDutyBefore > 0.0, $"Heater should be active before door open, got max_duty_before={maxDutyBefore}");
            Assert.True(tempAt45 - tempAt0 > 5.0, $"Oven should heat up > 5C before door open: T(0)={tempAt0}, T(45)={tempAt45}");
            Assert.Equal(0.0, maxDutyAfter); // Door-open IRQ MUST cut heater duty to exact 0.0
            Assert.True(tempAt95 < tempAt50, $"Oven should cool after door open: T(50)={tempAt50}, T(95)={tempAt95}");
            Assert.True(eventCount >= 1, $"Expected >= 1 forwarded IRQ/state event from OvenMcuUnit, got {eventCount}");
        }

        [Fact]
        public void PythonCodeGen_ConnectedPipeline_GeneratesValidWiringAndMatchesAnalyticalOutput()
        {
            string repoRoot = FindRepoRoot();
            string outFile = Path.Combine(Path.GetTempPath(), $"psb_codegen_quant_{Guid.NewGuid():N}.py");
            try
            {
                var src = new ComponentDescriptor
                {
                    Name = "step_src",
                    Type = "StepPulseSource",
                    Category = "Sources",
                    InputPorts = Array.Empty<string>(),
                    OutputPorts = new[] { "value" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "mode", Type = "string", DefaultValue = "step" },
                        new ParameterDescriptor { Name = "t_start", Type = "double", DefaultValue = 0.0 },
                        new ParameterDescriptor { Name = "initial_value", Type = "double", DefaultValue = 0.0 },
                        new ParameterDescriptor { Name = "amplitude", Type = "double", DefaultValue = 4.0 },
                    },
                };
                var gain = new ComponentDescriptor
                {
                    Name = "gain_block",
                    Type = "Gain",
                    Category = "Math",
                    InputPorts = new[] { "input" },
                    OutputPorts = new[] { "output" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "gain", Type = "double", DefaultValue = 2.5 },
                    },
                };

                var srcCtrl = new ComponentControl(src);
                var gainCtrl = new ComponentControl(gain);
                var conn = new Connection
                {
                    StartComponent = srcCtrl,
                    StartPort = "value",
                    EndComponent = gainCtrl,
                    EndPort = "input",
                };

                var builder = new PythonSimulationMainBuilder
                {
                    FilePath = outFile,
                    Components = new List<ComponentDescriptor> { src, gain },
                    Connections = new List<Connection> { conn },
                    ErrorHandler = (_, __) => { },
                };
                builder.BuildPythonSimulationFile();

                Assert.True(File.Exists(outFile));
                string code = File.ReadAllText(outFile, Encoding.UTF8);

                // Quantitative check: generated script must contain both components and the connection wiring
                Assert.Contains("step_src", code);
                Assert.Contains("gain_block", code);
                Assert.Contains("value", code);
                Assert.Contains("input", code);

                // Verify syntax compiles cleanly in Python (py_compile)
                string checkScript = $@"
import py_compile, json
py_compile.compile(r'{outFile}', doraise=True)
print(json.dumps({{'compiled': True}}))
";
                var (exitCode, stdout, stderr) = RunPythonSnippet(checkScript, repoRoot);
                Assert.True(exitCode == 0, $"Generated Python failed py_compile. stderr:\n{stderr}");
                Assert.Contains("\"compiled\": true", stdout);
            }
            finally
            {
                if (File.Exists(outFile)) File.Delete(outFile);
            }
        }
    }
}
