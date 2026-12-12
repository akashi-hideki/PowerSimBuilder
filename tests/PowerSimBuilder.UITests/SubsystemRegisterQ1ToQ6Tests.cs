// tests/PowerSimBuilder.UITests/SubsystemRegisterQ1ToQ6Tests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace PowerSimBuilder.UITests
{
    /// <summary>
    /// GUI-path tests for subsystem registration Q1..Q6.
    /// Each test builds a .psbproj matching what MainForm.SaveProjectToPath
    /// produces (same shape as project.json we inspected), then drives
    /// SubsystemExporter.Export — i.e. the exact pipeline the toolbar
    /// button uses. Verifies generated subsystem.py / subsystem.yaml.
    /// </summary>
    [Collection("SubsystemExporterSerial")]
    public sealed class SubsystemRegisterQ1ToQ6Tests : IDisposable
    {
        private readonly string _workDir;

        public SubsystemRegisterQ1ToQ6Tests()
        {
            _workDir = Path.Combine(Path.GetTempPath(),
                "psb_qtest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_workDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_workDir, recursive: true); } catch { }
        }

        // =====================================================================
        // Q1 — Recursive subsystem (known limitation, documented)
        // =====================================================================
        [Fact(DisplayName = "Q1: recursive subsystem emits python_runtime import (known limitation)")]
        public void Q1_RecursiveSubsystem_KnownLimitation()
        {
            var proj = Path.Combine(_workDir, "q1.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q1", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("OvenController1", "OvenController",
                        inputs:  new[] { "PID Controller.setpoint" },
                        outputs: new[] { "OvenChamber.heater_power" }),
                    Component("Gain1", "Gain",
                        inputs:  new[] { "in" },
                        outputs: new[] { "out" }),
                },
                connections: new JsonArray
                {
                    Connection("OvenController1.OvenChamber.heater_power", "Gain1.in"),
                }));

            var outDir = Path.Combine(_workDir, "q1out");
            SubsystemExporter.Export(proj, "Q1Sub", outDir);

            var py = File.ReadAllText(Path.Combine(outDir, "subsystem.py"));
            var importLines = py.Split('\n')
                .Where(l => l.Contains("import") && l.Contains("OvenController"))
                .ToList();

            // Document current (limitation) behavior:
            Assert.Contains(importLines, l => l.Contains("python_runtime.components"));
            Assert.DoesNotContain(importLines, l => l.Contains("user_components"));
        }

        // =====================================================================
        // Q2 — Parameter name collision: yaml loses per-instance values
        // =====================================================================
        [Fact(DisplayName = "Q2: yaml flattens colliding keys; .py preserves per-component values")]
        public void Q2_ParameterCollision_InformationLossInYaml()
        {
            var proj = Path.Combine(_workDir, "q2.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q2", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("PID_A", "PIDController",
                        inputs:  new[] { "setpoint", "measured" },
                        outputs: new[] { "control" },
                        parameters: new Dictionary<string, object>
                        {
                            ["kp"] = 0.01, ["ki"] = 0.0001,
                        }),
                    Component("PID_B", "PIDController",
                        inputs:  new[] { "setpoint", "measured" },
                        outputs: new[] { "control" },
                        parameters: new Dictionary<string, object>
                        {
                            ["kp"] = 0.99, ["ki"] = 0.5,
                        }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, "q2out");
            SubsystemExporter.Export(proj, "Q2Sub", outDir);

            var py = File.ReadAllText(Path.Combine(outDir, "subsystem.py"));
            var yaml = File.ReadAllText(Path.Combine(outDir, "subsystem.yaml"));

            // .py preserves both kp values (per-instance)
            Assert.Contains("self._pid_a.parameters[\"kp\"] = 0.01", py);
            Assert.Contains("self._pid_b.parameters[\"kp\"] = 0.99", py);

            // yaml flattens to a single kp (dict-order-dependent)
            var kpMatches = System.Text.RegularExpressions.Regex.Matches(
                yaml, @"^  kp:\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.Single(kpMatches); // exactly one, information loss
        }

        // =====================================================================
        // Q3 — t_end propagation from metadata.tEnd -> yaml t_end
        // =====================================================================
        [Theory(DisplayName = "Q3: tEnd propagates to yaml.t_end")]
        [InlineData(1.0)]
        [InlineData(5.0)]
        [InlineData(42.5)]
        [InlineData(300.0)]
        public void Q3_TEnd_Propagation(double tEnd)
        {
            var tag = "q3_" + tEnd.ToString("0.0");
            var proj = Path.Combine(_workDir, tag + ".psbproj");
            WritePsbproj(proj, BuildProject(
                name: tag, tEnd: tEnd,
                components: new JsonArray
                {
                    Component("G", "Gain", new[] { "in" }, new[] { "out" }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, tag + "out");
            SubsystemExporter.Export(proj, "Q3Sub_" + tEnd.ToString("0.0"), outDir);

            var yaml = File.ReadAllText(Path.Combine(outDir, "subsystem.yaml"));
            var m = System.Text.RegularExpressions.Regex.Match(
                yaml, @"^t_end:\s*(.+)$",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.True(m.Success, "t_end missing in yaml");
            Assert.Equal(tEnd, double.Parse(m.Groups[1].Value.Trim(),
                System.Globalization.CultureInfo.InvariantCulture));
        }

        // =====================================================================
        // Q4 — Jacobi order: internal connection assignment BEFORE both update() calls
        // =====================================================================
        [Fact(DisplayName = "Q4: internal connection read precedes all update() calls (Jacobi)")]
        public void Q4_JacobiOrder_ConnectionBeforeUpdates()
        {
            var proj = Path.Combine(_workDir, "q4.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q4", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("A", "Gain", new[] { "inA" }, new[] { "outA" }),
                    Component("B", "Gain", new[] { "inB" }, new[] { "outB" }),
                },
                connections: new JsonArray
                {
                    Connection("A.outA", "B.inB"),
                }));

            var outDir = Path.Combine(_workDir, "q4out");
            SubsystemExporter.Export(proj, "Q4Sub", outDir);

            var lines = File.ReadAllText(Path.Combine(outDir, "subsystem.py"))
                .Split('\n');

            var updateStart = Array.FindIndex(lines, l => l.Contains("def update"));
            Assert.True(updateStart >= 0, "def update() not found");

            // end of update(): first line at column 0 or next "    def "
            var updateEnd = lines.Length;
            for (int i = updateStart + 1; i < lines.Length; i++)
            {
                var s = lines[i];
                if (s.StartsWith("    def ") || (s.Length > 0 && !s.StartsWith(" ")))
                { updateEnd = i; break; }
            }

            int? connLine = null;
            var updateCalls = new List<int>();
            for (int i = updateStart; i < updateEnd; i++)
            {
                if (connLine == null &&
                    lines[i].Contains("inputs[\"inB\"]") &&
                    lines[i].Contains("outputs[\"outA\"]"))
                    connLine = i;
                if (System.Text.RegularExpressions.Regex.IsMatch(
                    lines[i], @"self\._[ab]\.update\("))
                    updateCalls.Add(i);
            }

            Assert.NotNull(connLine);
            Assert.NotEmpty(updateCalls);
            Assert.True(connLine.Value < updateCalls.Min(),
                $"connection at L{connLine} must precede min update() at L{updateCalls.Min()}");
        }

        // =====================================================================
        // Q5 — Boundary I/O initialized to 0.0
        // =====================================================================
        [Fact(DisplayName = "Q5: all boundary inputs/outputs initialized to 0.0")]
        public void Q5_BoundaryInit_Zero()
        {
            var proj = Path.Combine(_workDir, "q5.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q5", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("C1", "Gain",
                        inputs:  new[] { "inA", "inB" },
                        outputs: new[] { "outX" }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, "q5out");
            SubsystemExporter.Export(proj, "Q5Sub", outDir);

            var py = File.ReadAllText(Path.Combine(outDir, "subsystem.py"));
            foreach (var key in new[] {
                "self.inputs[\"C1.inA\"] = 0.0",
                "self.inputs[\"C1.inB\"] = 0.0",
                "self.outputs[\"C1.outX\"] = 0.0",
            })
            {
                Assert.Contains(key, py);
            }
        }

        // =====================================================================
        // Q6 — Single component -> all ports become boundary
        // =====================================================================
        [Fact(DisplayName = "Q6: single component promotes all ports to boundary")]
        public void Q6_SingleComponent_AllPortsBoundary()
        {
            var proj = Path.Combine(_workDir, "q6.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q6", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("Solo", "Gain",
                        inputs:  new[] { "inA", "inB", "inC" },
                        outputs: new[] { "outX", "outY" }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, "q6out");
            SubsystemExporter.Export(proj, "Q6Sub", outDir);

            var yaml = File.ReadAllText(Path.Combine(outDir, "subsystem.yaml"));
            var inputKeys  = YamlSectionKeys(yaml, "inputs");
            var outputKeys = YamlSectionKeys(yaml, "outputs");

            Assert.Equal(3, inputKeys.Count);
            Assert.Equal(2, outputKeys.Count);
            Assert.Contains(inputKeys,  k => k.Contains("Solo.inA"));
            Assert.Contains(inputKeys,  k => k.Contains("Solo.inB"));
            Assert.Contains(inputKeys,  k => k.Contains("Solo.inC"));
            Assert.Contains(outputKeys, k => k.Contains("Solo.outX"));
            Assert.Contains(outputKeys, k => k.Contains("Solo.outY"));
        }

        // =====================================================================
        // helpers
        // =====================================================================
        private static JsonObject BuildProject(
            string name, double tEnd, JsonArray components, JsonArray connections)
        {
            return new JsonObject
            {
                ["schemaVersion"] = "2.0",
                ["metadata"] = new JsonObject
                {
                    ["name"] = name,
                    ["description"] = "",
                    ["createdAt"] = "2026-12-12T00:00:00Z",
                    ["createdBy"] = "UITest",
                    ["dt"] = 0.001,
                    ["tEnd"] = tEnd,
                },
                ["components"] = components,
                ["connections"] = connections,
            };
        }

        private static JsonObject Component(
            string instance, string type,
            string[] inputs, string[] outputs,
            Dictionary<string, object>? parameters = null)
        {
            var pArr = new JsonArray();
            var pObj = new JsonObject();
            if (parameters != null)
            {
                foreach (var kv in parameters)
                {
                    pArr.Add(new JsonObject
                    {
                        ["Name"] = kv.Key,
                        ["Type"] = kv.Value is bool ? "bool" : "double",
                        ["DefaultValue"] = JsonValue.Create(kv.Value),
                    });
                    pObj[kv.Key] = JsonValue.Create(kv.Value);
                }
            }
            var inArr = new JsonArray();
            foreach (var p in inputs) inArr.Add(p);
            var outArr = new JsonArray();
            foreach (var p in outputs) outArr.Add(p);

            return new JsonObject
            {
                ["instanceName"] = instance,
                ["descriptor"] = new JsonObject
                {
                    ["Name"] = instance,
                    ["Type"] = type,
                    ["Category"] = "Test",
                    ["Parameters"] = pArr,
                    ["InputPorts"] = inArr,
                    ["OutputPorts"] = outArr,
                },
                ["parameters"] = pObj,
                ["location"] = new JsonObject { ["x"] = 0, ["y"] = 0 },
            };
        }

        private static JsonObject Connection(string from, string to)
            => new JsonObject { ["from"] = from, ["to"] = to };

        private static void WritePsbproj(string path, JsonObject root)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            var entry = zip.CreateEntry("project.json");
            using var s = entry.Open();
            using var w = new StreamWriter(s);
            w.Write(root.ToJsonString());
        }

        private static List<string> YamlSectionKeys(string yaml, string section)
        {
            var keys = new List<string>();
            var m = System.Text.RegularExpressions.Regex.Match(yaml,
                $"^{System.Text.RegularExpressions.Regex.Escape(section)}:\\s*$" +
                @"((?:\n[ \t]+.+)*)",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            if (!m.Success) return keys;
            foreach (var line in m.Groups[1].Value.Split('\n'))
            {
                var mm = System.Text.RegularExpressions.Regex.Match(line,
                    @"^  (\S[^:]*):");
                if (mm.Success) keys.Add(mm.Groups[1].Value.Trim());
            }
            return keys;
        }
    }
}