using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using PowerSimBuilder;
using Xunit;

namespace PowerSimBuilder.Tests.Simulation
{
    public class PlotSignalSelectionTests
    {
        [Fact]
        public void BuildAutoSignals_DeduplicatesBranchingConnections()
        {
            var srcDesc = new ComponentDescriptor
            {
                Name = "OvenChamber",
                Type = "OvenChamber",
                OutputPorts = new[] { "oven_current_temp", "boiler_temp" },
            };
            var pidDesc = new ComponentDescriptor
            {
                Name = "PID",
                Type = "PIDController",
                InputPorts = new[] { "measured" },
                OutputPorts = new[] { "control" },
            };
            var ctrlDesc = new ComponentDescriptor
            {
                Name = "Ctrl",
                Type = "ControllerBox",
                InputPorts = new[] { "oven_current_temp" },
                OutputPorts = new[] { "heater_top_duty" },
            };

            var cOven = new ComponentControl(srcDesc) { InstanceName = "oven" };
            var cPid = new ComponentControl(pidDesc) { InstanceName = "pid" };
            var cCtrl = new ComponentControl(ctrlDesc) { InstanceName = "ctrl" };

            // Branching output: oven.oven_current_temp feeds BOTH pid and ctrl
            var conns = new List<Connection>
            {
                new Connection { StartComponent = cOven, StartPort = "oven_current_temp", EndComponent = cPid, EndPort = "measured" },
                new Connection { StartComponent = cOven, StartPort = "oven_current_temp", EndComponent = cCtrl, EndPort = "oven_current_temp" },
                new Connection { StartComponent = cPid, StartPort = "control", EndComponent = cCtrl, EndPort = "oven_current_temp" },
            };

            var autoSignals = PlotSignalCatalog.BuildAutoSignals(new List<ComponentControl> { cOven, cPid, cCtrl }, conns);
            Assert.Equal(2, autoSignals.Count);
            Assert.Equal("oven_oven_current_temp", autoSignals[0].Name);
            Assert.Equal("pid_control", autoSignals[1].Name);
        }

        [Fact]
        public void PythonSimulationMainBuilder_EmitsCustomPlotSignals_AndSectionSupport()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_plotsig_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".py");
            try
            {
                var builder = new PythonSimulationMainBuilder
                {
                    FilePath = tmp,
                    TEnd = 10.0,
                    Components = new List<ComponentDescriptor>(),
                    ComponentInstances = new List<ComponentControl>(),
                    Connections = new List<Connection>(),
                    PlotSignals = new List<PlotSignalConfig>
                    {
                        new PlotSignalConfig
                        {
                            Name = "Chamber Temp (C)",
                            Component = "oven",
                            Port = "oven_current_temp",
                            Section = "outputs",
                            Enabled = true,
                            Color = "#112233",
                            LineStyle = "--",
                        },
                        new PlotSignalConfig
                        {
                            Name = "Setpoint In",
                            Component = "pid",
                            Port = "setpoint",
                            Section = "inputs",
                            Enabled = true,
                            Color = "#445566",
                            LineStyle = "-.",
                        },
                        new PlotSignalConfig
                        {
                            Name = "Hidden Signal",
                            Component = "oven",
                            Port = "boiler_temp",
                            Section = "outputs",
                            Enabled = false,
                            Color = "#778899",
                            LineStyle = ":",
                        },
                    },
                };

                builder.BuildPythonSimulationFile();
                var code = File.ReadAllText(tmp);
                Assert.Contains("'name': 'Chamber Temp (C)'", code);
                Assert.Contains("'section': 'outputs'", code);
                Assert.Contains("'section': 'inputs'", code);
                Assert.Contains("'enabled': True", code);
                Assert.Contains("'enabled': False", code);
                Assert.Contains("section_name = signal.get('section', 'outputs')", code);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        [Fact]
        public void ProjectArchive_RoundTripsPlotSignals_AndOmitsWhenNull()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_ps_rt_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                using var dCanvas = new DesignCanvas();
                using var dPalette = new ComponentPalette();
                var manager = new CanvasManager(dCanvas, dPalette);

                // 1. Default null PlotSignals -> omitted in JSON for legacy parity
                var legacyArchive = Path.Combine(tmp, "legacy.psbproj");
                var v2Legacy = manager.SaveModel().FromCanvasModel("legacy");
                ProjectArchive.Save(legacyArchive, v2Legacy, new ProjectArchive.ArchiveOptions
                {
                    IncludeComponents = false,
                    IncludeGenerated = false,
                    IncludeFmu = false,
                    IncludeRunHistory = false,
                });
                using (var z = ZipFile.OpenRead(legacyArchive))
                using (var sr = new StreamReader(z.GetEntry("project.json")!.Open()))
                {
                    Assert.DoesNotContain("plotSignals", sr.ReadToEnd());
                }

                // 2. Configured PlotSignals -> persists cleanly through FromCanvasModel / Save / Load / ToCanvasModel
                manager.PlotSignals = new List<PlotSignalConfig>
                {
                    new PlotSignalConfig
                    {
                        Name = "Custom Out",
                        Component = "gain1",
                        Port = "output",
                        Section = "outputs",
                        Enabled = true,
                        Color = "#ABCDEF",
                        LineStyle = "--",
                    },
                };

                var customArchive = Path.Combine(tmp, "custom.psbproj");
                var v2Custom = manager.SaveModel().FromCanvasModel("custom");
                ProjectArchive.Save(customArchive, v2Custom, new ProjectArchive.ArchiveOptions
                {
                    IncludeComponents = false,
                    IncludeGenerated = false,
                    IncludeFmu = false,
                    IncludeRunHistory = false,
                });

                var (loadedV2, _) = ProjectArchive.Load(customArchive, extractArtifacts: false);
                var reloadedModel = loadedV2.ToCanvasModel();
                Assert.NotNull(reloadedModel.PlotSignals);
                Assert.Single(reloadedModel.PlotSignals);
                Assert.Equal("Custom Out", reloadedModel.PlotSignals[0].Name);
                Assert.Equal("#ABCDEF", reloadedModel.PlotSignals[0].Color);
                Assert.Equal("--", reloadedModel.PlotSignals[0].LineStyle);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void ComputeCanvasHash_ChangesWhenPlotSignalsChange()
        {
            using var dCanvas = new DesignCanvas();
            using var dPalette = new ComponentPalette();
            var manager = new CanvasManager(dCanvas, dPalette);

            var hash1 = ProjectSimulationWorkspace.ComputeCanvasHash(manager, 10.0);
            manager.PlotSignals = new List<PlotSignalConfig>
            {
                new PlotSignalConfig { Component = "gain1", Port = "output", Enabled = true },
            };
            var hash2 = ProjectSimulationWorkspace.ComputeCanvasHash(manager, 10.0);
            Assert.NotEqual(hash1, hash2);
        }

        [Fact]
        public void PlotSignalsForm_InitializesCandidatesForWiredAndUnwiredPorts()
        {
            using var dCanvas = new DesignCanvas();
            using var dPalette = new ComponentPalette();
            var manager = new CanvasManager(dCanvas, dPalette);

            var desc = new ComponentDescriptor
            {
                Name = "SensorBlock",
                Type = "Gain",
                InputPorts = new[] { "in1" },
                OutputPorts = new[] { "out_main", "out_diag" },
            };
            manager.AddComponent(desc, new Point(50, 50));

            using var dlg = new PlotSignalsForm(manager, null);
            var grids = dlg.Controls.Find("gridSignals", true);
            Assert.Single(grids);
            var dgv = Assert.IsType<System.Windows.Forms.DataGridView>(grids[0]);
            Assert.Equal(2, dgv.Rows.Count);
            Assert.True(Convert.ToBoolean(dgv.Rows[0].Cells["colEnabled"].Value));
            Assert.False(Convert.ToBoolean(dgv.Rows[1].Cells["colEnabled"].Value));
            var candidates = PlotSignalCatalog.BuildSelectableCandidates(manager, null, includeInputs: false);
            Assert.Equal(2, candidates.Count);
            Assert.True(candidates[0].Config.Enabled);
            Assert.False(candidates[1].Config.Enabled); // unwired extra output stays unchecked by default

            var withInputs = PlotSignalCatalog.BuildSelectableCandidates(manager, null, includeInputs: true);
            Assert.Equal(3, withInputs.Count);
            Assert.Equal("inputs", withInputs[2].Config.Section);
        }

        [Fact]
        public void ReplaceAndParsePlotSignalsInScript_PreservesSurroundingCode()
        {
            const string sampleScript =
                "def main():\n" +
                "    kp = 0.05\n" +
                "\n" +
                "plot_config = {\n" +
                "    'signals': [\n" +
                "        {'name': 'old_sig', 'component': 'pid', 'port': 'control', 'enabled': True, 'color': '#111111', 'line_style': '-'},\n" +
                "    ],\n" +
                "    'global_settings': {\n" +
                "        'layout': 'multiaxis',\n" +
                "    }\n" +
                "}\n";

            var newSignals = new List<PlotSignalConfig>
            {
                new PlotSignalConfig
                {
                    Name = "New Temp",
                    Component = "oven",
                    Port = "oven_current_temp",
                    Section = "outputs",
                    Enabled = true,
                    Color = "#FF0000",
                    LineStyle = "--",
                },
                new PlotSignalConfig
                {
                    Name = "Hidden In",
                    Component = "pid",
                    Port = "setpoint",
                    Section = "inputs",
                    Enabled = false,
                    Color = "#00FF00",
                    LineStyle = ":",
                },
            };

            var replaced = PlotSignalCatalog.ReplacePlotSignalsInScript(sampleScript, newSignals);
            Assert.Contains("kp = 0.05", replaced);
            Assert.Contains("'layout': 'multiaxis'", replaced);
            Assert.DoesNotContain("old_sig", replaced);
            Assert.Contains("'name': 'New Temp'", replaced);

            var parsed = PlotSignalCatalog.ParsePlotSignalsFromScript(replaced);
            Assert.NotNull(parsed);
            Assert.Equal(2, parsed!.Count);
            Assert.Equal("New Temp", parsed[0].Name);
            Assert.True(parsed[0].Enabled);
            Assert.Equal("inputs", parsed[1].Section);
            Assert.False(parsed[1].Enabled);
        }

        [Fact]
        public void PythonEditorForm_ShowsPlotSignalsButton_OnlyWhenRunEnabled()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_ed_ps_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".py");
            File.WriteAllText(tmp, "print('hi')\n");
            try
            {
                using (var edSim = new PythonEditorForm(tmp, enableRunButtons: true))
                {
                    var btn = edSim.Controls.Find("btnPlotSignals", true);
                    Assert.Single(btn);
                    Assert.True(edSim.Test_BtnPlotSignalsVisible);
                }
                using (var edComp = new PythonEditorForm(tmp, enableRunButtons: false))
                {
                    var btn = edComp.Controls.Find("btnPlotSignals", true);
                    Assert.Single(btn);
                    Assert.False(edComp.Test_BtnPlotSignalsVisible);
                }
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        [Fact]
        public void UncheckingSignalInPlotSignalsForm_UpdatesEditorAndDiskScript_EndToEnd()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_uncheck_e2e_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                using var dCanvas = new DesignCanvas();
                using var dPalette = new ComponentPalette();
                var manager = new CanvasManager(dCanvas, dPalette);

                var c1 = new ComponentDescriptor { Name = "PID", Type = "PIDController", OutputPorts = new[] { "control" } };
                var c2 = new ComponentDescriptor { Name = "Oven", Type = "OvenChamber", OutputPorts = new[] { "oven_current_temp", "boiler_temp" } };
                manager.AddComponent(c1, new Point(50, 50));
                manager.AddComponent(c2, new Point(250, 50));
                var inst1 = manager.GetAllComponents()[0];
                var inst2 = manager.GetAllComponents()[1];
                inst1.InstanceName = "pid";
                inst2.InstanceName = "oven";
                var conn = new Connection { StartComponent = inst1, StartPort = "control", EndComponent = inst2, EndPort = "oven_current_temp" };
                var conn2 = new Connection { StartComponent = inst2, StartPort = "oven_current_temp", EndComponent = inst1, EndPort = "control" };
                dCanvas.AddConnection(conn);
                dCanvas.AddConnection(conn2);

                var scriptPath = Path.Combine(tmp, "demo_main.py");
                var builder = new PythonSimulationMainBuilder
                {
                    FilePath = scriptPath,
                    TEnd = 5.0,
                    Components = manager.UsedComponentDescriptors,
                    ComponentInstances = manager.GetAllComponents(),
                    Connections = manager.Connections,
                };
                builder.BuildPythonSimulationFile();

                var initialCode = File.ReadAllText(scriptPath);
                Assert.Contains("'name': 'pid_control'", initialCode);
                Assert.Contains("'name': 'oven_oven_current_temp'", initialCode);

                // Open PlotSignalsForm, uncheck first signal via DataGridView cell, click OK
                using var dlg = new PlotSignalsForm(manager, null);
                var grid = Assert.IsType<System.Windows.Forms.DataGridView>(dlg.Controls.Find("gridSignals", true)[0]);
                var okBtn = Assert.IsType<System.Windows.Forms.Button>(dlg.Controls.Find("btnPlotSignalsOk", true)[0]);
                dlg.Show();
                grid.Rows[0].Cells["colEnabled"].Value = false;
                okBtn.PerformClick();

                Assert.NotNull(dlg.ResultSignals);
                Assert.False(dlg.ResultSignals[0].Enabled);
                Assert.True(dlg.ResultSignals[1].Enabled);

                using var ed = new PythonEditorForm(scriptPath, enableRunButtons: true);
                ed.CanvasManager = manager;
                ed.ApplyPlotSignalsToEditor(dlg.ResultSignals);

                var diskCode = File.ReadAllText(scriptPath);
                Assert.Contains("'name': 'pid_control', 'component': 'pid', 'port': 'control', 'section': 'outputs', 'enabled': False", diskCode);
                Assert.Contains("'name': 'oven_oven_current_temp', 'component': 'oven', 'port': 'oven_current_temp', 'section': 'outputs', 'enabled': True", diskCode);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }
    }
}
