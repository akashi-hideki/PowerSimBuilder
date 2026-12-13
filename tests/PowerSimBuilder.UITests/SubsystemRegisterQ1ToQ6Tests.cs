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
        // Q1 — Nested subsystem uses user_components import (Phase 4)
        // =====================================================================
        [Fact(DisplayName = "Q1: nested subsystem emits user_components import")]
        public void Q1_NestedSubsystem_UsesUserComponentsImport()
        {
            var ucDir = Path.Combine(_workDir, "q1_uc");
            var childDir = Path.Combine(ucDir, "OvenController");
            Directory.CreateDirectory(childDir);
            File.WriteAllText(Path.Combine(childDir, "subsystem.py"),
                "from python_runtime import Component\nclass OvenController(Component):\n    pass\n");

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

            var outDir = Path.Combine(ucDir, "Q1Sub");
            SubsystemExporter.Export(proj, "Q1Sub", outDir);

            var py = File.ReadAllText(Path.Combine(outDir, "subsystem.py"));
            var importLines = py.Split('\n')
                .Where(l => l.Contains("import") && l.Contains("OvenController"))
                .ToList();

            Assert.Contains(importLines, l => l.Contains("user_components.OvenController.subsystem"));
            Assert.DoesNotContain(importLines, l => l.Contains("python_runtime.components"));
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

            // yaml disambiguates colliding kp keys per component
            Assert.Contains("  PID_A.kp:", yaml);
            Assert.Contains("  PID_B.kp:", yaml);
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
            SubsystemExporter.Export(proj, "Q3Sub_" + tEnd.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).Replace(".", "_"), outDir);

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
        // Q7 — Externalized parameters exposed in subsystem.py & subsystem.yaml
        // =====================================================================
        [Fact(DisplayName = "Q7: external parameters exposed and synced in update()")]
        public void Q7_ExternalParameters_ExposedAndSynced()
        {
            var proj = Path.Combine(_workDir, "q7.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q7", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("Gain1", "Gain",
                        inputs:  new[] { "input" },
                        outputs: new[] { "output" },
                        parameters: new Dictionary<string, object> { ["gain"] = 2.5 }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, "q7out");
            SubsystemExporter.Export(proj, "Q7Sub", outDir);

            var py = File.ReadAllText(Path.Combine(outDir, "subsystem.py"));
            var yaml = File.ReadAllText(Path.Combine(outDir, "subsystem.yaml"));
            Assert.Contains("\"gain\": 2.5", py);
            Assert.Contains("self.parameters.get(\"gain\"", py);
            Assert.Contains("  gain:", yaml);
        }

        // =====================================================================
        // Q8 — Description saved into subsystem.yaml
        // =====================================================================
        [Fact(DisplayName = "Q8: description parameter propagates to subsystem.yaml")]
        public void Q8_Description_SavedToYaml()
        {
            var proj = Path.Combine(_workDir, "q8.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q8", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("G1", "Gain", new[] { "input" }, new[] { "output" }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, "q8out");
            SubsystemExporter.Export(proj, "Q8Sub", outDir,
                description: "Motor speed controller");

            var yaml = File.ReadAllText(Path.Combine(outDir, "subsystem.yaml"));
            Assert.Contains("Motor speed controller", yaml);
        }

        // =====================================================================
        // Q9 — Cycle detection warning
        // =====================================================================
        [Fact(DisplayName = "Q9: cycle triggers warning and sets has_cycle in yaml")]
        public void Q9_Cycle_DetectedAndWarned()
        {
            var proj = Path.Combine(_workDir, "q9.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q9", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("A", "Gain", new[] { "in" }, new[] { "out" }),
                    Component("B", "Gain", new[] { "in" }, new[] { "out" }),
                },
                connections: new JsonArray
                {
                    Connection("A.out", "B.in"),
                    Connection("B.out", "A.in"),
                }));

            var outDir = Path.Combine(_workDir, "q9out");
            var res = SubsystemExporter.Export(proj, "Q9Sub", outDir);
            var yaml = File.ReadAllText(Path.Combine(outDir, "subsystem.yaml"));
            Assert.Contains("[WARN]", res.Stdout);
            Assert.Contains("has_cycle: true", yaml);
        }

        // =====================================================================
        // Q10 — Python reserved keyword rejection
        // =====================================================================
        [Theory(DisplayName = "Q10: Python keywords rejected by exporter")]
        [InlineData("class")]
        [InlineData("import")]
        [InlineData("True")]
        public void Q10_ReservedKeyword_Rejected(string badName)
        {
            var proj = Path.Combine(_workDir, $"q10_{badName}.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q10", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("G1", "Gain", new[] { "in" }, new[] { "out" }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, $"q10out_{badName}");
            Assert.ThrowsAny<Exception>(() =>
                SubsystemExporter.Export(proj, badName, outDir));
        }

        // =====================================================================
        // Q11 — Safe atomic overwrite removes stale files
        // =====================================================================
        [Fact(DisplayName = "Q11: overwrite removes stale files from previous export")]
        public void Q11_Overwrite_RemovesStaleFiles()
        {
            var proj = Path.Combine(_workDir, "q11.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "Q11", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("G1", "Gain", new[] { "in" }, new[] { "out" }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, "q11out");
            Directory.CreateDirectory(outDir);
            var staleFile = Path.Combine(outDir, "stale_old.txt");
            File.WriteAllText(staleFile, "stale");

            SubsystemExporter.Export(proj, "Q11Sub", outDir);
            Assert.False(File.Exists(staleFile));
            Assert.True(File.Exists(Path.Combine(outDir, "subsystem.py")));
            Assert.True(File.Exists(Path.Combine(outDir, "subsystem.yaml")));
        }


        // =====================================================================
        // Phase 2 — External port renaming, unit/description & scanner roundtrip
        // =====================================================================
        [Fact(DisplayName = "P2: external port rename + unit/desc roundtrips through scanner")]
        public void P2_PortRenaming_GeneratesMappedPyAndYaml()
        {
            var proj = Path.Combine(_workDir, "p2_proj.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "P2", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("Gain1", "Gain",
                        inputs:  new[] { "input" },
                        outputs: new[] { "output" },
                        parameters: new Dictionary<string, object> { ["gain"] = 2.5 }),
                },
                connections: new JsonArray()));

            var subRoot = Path.Combine(_workDir, "user_components", "P2Motor");
            var mappings = new List<SubsystemExporter.SubsystemPortSpec>
            {
                new SubsystemExporter.SubsystemPortSpec
                {
                    Direction = "input",
                    InternalPort = "Gain1.input",
                    ExternalPort = "Cmd",
                    Unit = "V",
                    Description = "Command signal",
                },
                new SubsystemExporter.SubsystemPortSpec
                {
                    Direction = "output",
                    InternalPort = "Gain1.output",
                    ExternalPort = "Out",
                    Unit = "A",
                    Description = "Output current",
                },
            };

            SubsystemExporter.Export(proj, "P2Motor", subRoot,
                description: "Renamed port subsystem", portMappings: mappings);

            var py = File.ReadAllText(Path.Combine(subRoot, "subsystem.py"));
            var yaml = File.ReadAllText(Path.Combine(subRoot, "subsystem.yaml"));
            Assert.Contains("self.inputs[\"Cmd\"] = 0.0", py);
            Assert.Contains("self.outputs[\"Out\"] = 0.0", py);
            Assert.Contains("Cmd: Gain1.input", yaml);
            Assert.Contains("port_metadata:", yaml);

            var descs = SubsystemComponentScanner.LoadSubsystemDescriptors(_workDir);
            var loaded = Assert.Single(descs);
            Assert.Equal("Renamed port subsystem", loaded.Description);
            Assert.Equal(new[] { "Cmd" }, loaded.InputPorts);
            Assert.Equal(new[] { "Out" }, loaded.OutputPorts);
            Assert.Contains(loaded.Parameters, p => p.Name == "gain");
            Assert.Contains(loaded.PortMetadataList,
                m => m.Direction == "input" && m.Name == "Cmd" && m.Unit == "V" && m.Description == "Command signal");
            Assert.Contains(loaded.PortMetadataList,
                m => m.Direction == "output" && m.Name == "Out" && m.Unit == "A" && m.Description == "Output current");
        }

        [Fact(DisplayName = "P2: duplicate external port name is rejected")]
        public void P2_DuplicateExternalPort_Rejected()
        {
            var proj = Path.Combine(_workDir, "p2_dup.psbproj");
            WritePsbproj(proj, BuildProject(
                name: "P2Dup", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("G1", "Gain", new[] { "input" }, new[] { "output" }),
                    Component("G2", "Gain", new[] { "input" }, new[] { "output" }),
                },
                connections: new JsonArray()));

            var outDir = Path.Combine(_workDir, "p2_dup_out");
            var dupMappings = new List<SubsystemExporter.SubsystemPortSpec>
            {
                new SubsystemExporter.SubsystemPortSpec { Direction = "input", InternalPort = "G1.input", ExternalPort = "Same" },
                new SubsystemExporter.SubsystemPortSpec { Direction = "input", InternalPort = "G2.input", ExternalPort = "Same" },
            };

            Assert.ThrowsAny<Exception>(() =>
                SubsystemExporter.Export(proj, "P2DupSub", outDir, portMappings: dupMappings));
        }


        // =====================================================================
        // Phase 3 — Versioning, source_project.psbproj, metadata & restore
        // =====================================================================
        [Fact(DisplayName = "P3: versioning, saved metadata & rollback roundtrip")]
        public void P3_VersioningAndSourceRoundtrip_Works()
        {
            var proj1 = Path.Combine(_workDir, "p3_v1.psbproj");
            WritePsbproj(proj1, BuildProject(
                name: "P3", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("Gain1", "Gain",
                        inputs:  new[] { "input" },
                        outputs: new[] { "output" },
                        parameters: new Dictionary<string, object> { ["gain"] = 2.5 }),
                },
                connections: new JsonArray()));

            var subRoot = Path.Combine(_workDir, "user_components", "P3Sub");
            SubsystemExporter.Export(proj1, "P3Sub", subRoot,
                description: "First version", changelog: "Initial");

            Assert.True(File.Exists(Path.Combine(subRoot, "source_project.psbproj")));
            Assert.True(File.Exists(Path.Combine(subRoot, "port_map.json")));

            var descs1 = SubsystemComponentScanner.LoadSubsystemDescriptors(_workDir);
            Assert.Equal("1.0.0", Assert.Single(descs1).Version);

            var proj2 = Path.Combine(_workDir, "p3_v2.psbproj");
            WritePsbproj(proj2, BuildProject(
                name: "P3", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("Gain1", "Gain",
                        inputs:  new[] { "input" },
                        outputs: new[] { "output" },
                        parameters: new Dictionary<string, object> { ["gain"] = 5.5 }),
                },
                connections: new JsonArray()));

            SubsystemExporter.Export(proj2, "P3Sub", subRoot,
                description: "Second version", changelog: "Tuned gain");

            var meta2 = SubsystemExporter.LoadSavedMetadata(subRoot);
            Assert.Equal("1.0.1", meta2.Version);
            Assert.Equal(2, meta2.History.Count);
            Assert.Contains(meta2.History, h => h.Version == "1.0.0" && h.HasSnapshot);

            SubsystemExporter.RestoreVersion(subRoot, "1.0.0");
            var descsRestored = SubsystemComponentScanner.LoadSubsystemDescriptors(_workDir);
            Assert.Equal("1.0.0", Assert.Single(descsRestored).Version);
        }


        // =====================================================================
        // Q13 — Nested hierarchical subsystem export & scanner load
        // =====================================================================
        [Fact(DisplayName = "Q13: hierarchical subsystem exports user_components import & dependencies")]
        public void Q13_NestedSubsystem_ExportsAndLoads()
        {
            var ucDir = Path.Combine(_workDir, "user_components");
            var childProj = Path.Combine(_workDir, "q13_child.psbproj");
            WritePsbproj(childProj, BuildProject(
                name: "Child", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("G1", "Gain", new[] { "input" }, new[] { "output" },
                        parameters: new Dictionary<string, object> { ["gain"] = 2.5 }),
                },
                connections: new JsonArray()));
            SubsystemExporter.Export(childProj, "ChildUnit", Path.Combine(ucDir, "ChildUnit"));

            var parentComp = new JsonObject
            {
                ["instanceName"] = "U1",
                ["descriptor"] = new JsonObject
                {
                    ["Name"] = "ChildUnit",
                    ["Type"] = "Subsystem",
                    ["Category"] = "Subsystem",
                    ["Parameters"] = new JsonArray(),
                    ["InputPorts"] = new JsonArray { "G1.input" },
                    ["OutputPorts"] = new JsonArray { "G1.output" },
                },
                ["parameters"] = new JsonObject(),
                ["location"] = new JsonObject { ["x"] = 0, ["y"] = 0 },
            };

            var parentProj = Path.Combine(_workDir, "q13_parent.psbproj");
            WritePsbproj(parentProj, BuildProject(
                name: "Parent", tEnd: 5.0,
                components: new JsonArray { parentComp },
                connections: new JsonArray()));

            var parentDir = Path.Combine(ucDir, "ParentSys");
            SubsystemExporter.Export(parentProj, "ParentSys", parentDir);

            var py = File.ReadAllText(Path.Combine(parentDir, "subsystem.py"));
            Assert.Contains("from user_components.ChildUnit.subsystem import ChildUnit", py);

            var meta = SubsystemExporter.LoadSavedMetadata(parentDir);
            Assert.Contains("ChildUnit", meta.Dependencies);
        }

        // =====================================================================
        // Q14 — Save/reload & .psbsubsystem distribution package roundtrip
        // =====================================================================
        [Fact(DisplayName = "Q14: .psbsubsystem package bundles dependencies & imports cleanly")]
        public void Q14_SaveReloadAndPackageRoundtrip_Works()
        {
            var srcUc = Path.Combine(_workDir, "src_pkg", "user_components");
            var childProj = Path.Combine(_workDir, "q14_child.psbproj");
            WritePsbproj(childProj, BuildProject(
                name: "C", tEnd: 5.0,
                components: new JsonArray
                {
                    Component("G1", "Gain", new[] { "input" }, new[] { "output" }),
                },
                connections: new JsonArray()));
            SubsystemExporter.Export(childProj, "SubLeaf", Path.Combine(srcUc, "SubLeaf"));

            var parentComp = new JsonObject
            {
                ["instanceName"] = "Leaf1",
                ["descriptor"] = new JsonObject
                {
                    ["Name"] = "SubLeaf",
                    ["Type"] = "Subsystem",
                    ["Category"] = "Subsystem",
                    ["Parameters"] = new JsonArray(),
                    ["InputPorts"] = new JsonArray { "G1.input" },
                    ["OutputPorts"] = new JsonArray { "G1.output" },
                },
                ["parameters"] = new JsonObject(),
                ["location"] = new JsonObject { ["x"] = 0, ["y"] = 0 },
            };
            var parentProj = Path.Combine(_workDir, "q14_parent.psbproj");
            WritePsbproj(parentProj, BuildProject(
                name: "P", tEnd: 5.0,
                components: new JsonArray { parentComp },
                connections: new JsonArray()));
            SubsystemExporter.Export(parentProj, "SubTop", Path.Combine(srcUc, "SubTop"));

            var pkgPath = Path.Combine(_workDir, "dist", "SubTop.psbsubsystem");
            SubsystemExporter.ExportPackage("SubTop", pkgPath, srcUc);
            Assert.True(File.Exists(pkgPath));

            var dstRoot = Path.Combine(_workDir, "dst_pkg");
            var dstUc = Path.Combine(dstRoot, "user_components");
            SubsystemExporter.ImportPackage(pkgPath, dstUc);

            var descs = SubsystemComponentScanner.LoadSubsystemDescriptors(dstRoot);
            Assert.Contains(descs, d => d.Name == "SubTop");
            Assert.Contains(descs, d => d.Name == "SubLeaf");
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