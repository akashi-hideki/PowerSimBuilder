using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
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
            StaTestRunner.Run(() =>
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
            });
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
            StaTestRunner.Run(() =>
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
            });
        }

        [Fact]
        public void ComputeSplitSizes_MatchesPythonBalancedAndUnbalanced()
        {
            Assert.Equal(new[] { 4, 1 }, PlotSignalCatalog.ComputeSplitSizes(5, 4, balance: false));
            Assert.Equal(new[] { 3, 2 }, PlotSignalCatalog.ComputeSplitSizes(5, 4, balance: true));
            Assert.Equal(new[] { 2, 2, 2 }, PlotSignalCatalog.ComputeSplitSizes(6, 2, balance: false));
            Assert.Empty(PlotSignalCatalog.ComputeSplitSizes(0, 4, balance: true));
        }

        [Fact]
        public void PlotSettings_ReplaceAndParse_PreservesExtraKeysAndRoundTripsYLim()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_pset_rt_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".py");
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
                            Name = "temp",
                            Component = "oven",
                            Port = "temp",
                            Enabled = true,
                            Color = "#AA1122",
                            LineStyle = "-",
                            YMin = 0,
                            YMax = 250,
                        },
                    },
                    PlotSettings = new PlotSettingsConfig
                    {
                        Layout = "stacked",
                        MaxPerGraph = 2,
                        BalanceGraphs = true,
                        Title = "Oven Run",
                        XLabel = "Time [s]",
                        YLabel = "Deg C",
                        ShowGrid = false,
                        StartMaximized = false,
                    },
                };
                builder.BuildPythonSimulationFile();
                var code = File.ReadAllText(tmp);
                Assert.Contains("'ylim': (0, 250)", code);
                Assert.Contains("'layout': 'stacked'", code);
                Assert.Contains("'max_per_graph': 2", code);
                Assert.Contains("'balance_graphs': True", code);
                Assert.Contains("'grid': False", code);
                Assert.Contains("'figure_size': (24, 10.4)", code);

                var parsedSignals = PlotSignalCatalog.ParsePlotSignalsFromScript(code);
                Assert.NotNull(parsedSignals);
                Assert.Single(parsedSignals);
                Assert.Equal(0.0, parsedSignals[0].YMin);
                Assert.Equal(250.0, parsedSignals[0].YMax);

                var parsedSettings = PlotSignalCatalog.ParsePlotSettingsFromScript(code);
                Assert.NotNull(parsedSettings);
                Assert.Equal("stacked", parsedSettings.Layout);
                Assert.Equal(2, parsedSettings.MaxPerGraph);
                Assert.True(parsedSettings.BalanceGraphs);
                Assert.Equal("Oven Run", parsedSettings.Title);
                Assert.Equal("Time [s]", parsedSettings.XLabel);
                Assert.Equal("Deg C", parsedSettings.YLabel);
                Assert.False(parsedSettings.ShowGrid);
                Assert.False(parsedSettings.StartMaximized);

                var updated = PlotSignalCatalog.ReplacePlotConfigInScript(
                    code,
                    parsedSignals,
                    new PlotSettingsConfig { Layout = "overlay", MaxPerGraph = 3, BalanceGraphs = false, ShowGrid = true });
                Assert.Contains("'figure_size': (24, 10.4)", updated);
                Assert.Contains("'live_plot': True", updated);
                Assert.Contains("'layout': 'overlay'", updated);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        [Fact]
        public void ProjectArchive_RoundTripsPlotSettings_AndOmitsWhenDefault()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_pset_zip_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                using var dCanvas = new DesignCanvas();
                using var dPalette = new ComponentPalette();
                var manager = new CanvasManager(dCanvas, dPalette);

                var defPath = Path.Combine(tmp, "def.psbproj");
                ProjectArchive.Save(defPath, manager.SaveModel().FromCanvasModel("def"), new ProjectArchive.ArchiveOptions
                {
                    IncludeComponents = false,
                    IncludeGenerated = false,
                    IncludeFmu = false,
                    IncludeRunHistory = false,
                });
                using (var z = ZipFile.OpenRead(defPath))
                using (var sr = new StreamReader(z.GetEntry("project.json")!.Open()))
                {
                    Assert.DoesNotContain("plotSettings", sr.ReadToEnd());
                }

                manager.PlotSettings = new PlotSettingsConfig
                {
                    Layout = "overlay",
                    MaxPerGraph = 2,
                    BalanceGraphs = true,
                    Title = "Overlay Study",
                    ShowGrid = false,
                };
                manager.PlotSignals = new List<PlotSignalConfig>
                {
                    new PlotSignalConfig { Name = "sig1", Component = "c1", Port = "p1", YMin = -5, YMax = 15 }
                };

                var cusPath = Path.Combine(tmp, "cus.psbproj");
                ProjectArchive.Save(cusPath, manager.SaveModel().FromCanvasModel("cus"), new ProjectArchive.ArchiveOptions
                {
                    IncludeComponents = false,
                    IncludeGenerated = false,
                    IncludeFmu = false,
                    IncludeRunHistory = false,
                });

                var (loaded, _) = ProjectArchive.Load(cusPath, extractArtifacts: false);
                var model = loaded.ToCanvasModel();
                Assert.NotNull(model.PlotSettings);
                Assert.Equal("overlay", model.PlotSettings.Layout);
                Assert.Equal(2, model.PlotSettings.MaxPerGraph);
                Assert.True(model.PlotSettings.BalanceGraphs);
                Assert.Equal("Overlay Study", model.PlotSettings.Title);
                Assert.False(model.PlotSettings.ShowGrid);
                Assert.Equal(-5.0, model.PlotSignals[0].YMin);
                Assert.Equal(15.0, model.PlotSignals[0].YMax);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void ComputeCanvasHash_ChangesWhenPlotSettingsOrYLimChange()
        {
            using var dCanvas = new DesignCanvas();
            using var dPalette = new ComponentPalette();
            var manager = new CanvasManager(dCanvas, dPalette);

            var hashBase = ProjectSimulationWorkspace.ComputeCanvasHash(manager, 10.0);
            manager.PlotSettings = new PlotSettingsConfig { Layout = "stacked" };
            var hashStacked = ProjectSimulationWorkspace.ComputeCanvasHash(manager, 10.0);
            Assert.NotEqual(hashBase, hashStacked);

            manager.PlotSignals = new List<PlotSignalConfig>
            {
                new PlotSignalConfig { Component = "c1", Port = "p1", Enabled = true, YMin = 0, YMax = 10 },
            };
            var hashYLim1 = ProjectSimulationWorkspace.ComputeCanvasHash(manager, 10.0);
            manager.PlotSignals[0].YMax = 20;
            var hashYLim2 = ProjectSimulationWorkspace.ComputeCanvasHash(manager, 10.0);
            Assert.NotEqual(hashYLim1, hashYLim2);
        }

        [Fact]
        public void PlotPresetStore_SaveLoadAndDelete_WorksInIsolatedStore()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_presets_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
            try
            {
                var initial = PlotPresetStore.LoadAll(tmp);
                Assert.True(initial.Count >= 5);
                Assert.All(initial, p => Assert.True(p.IsBuiltIn));

                PlotPresetStore.SaveUserPreset(
                    "MyThermalView",
                    new PlotSettingsConfig { Layout = "stacked", MaxPerGraph = 3, Title = "Thermal" },
                    new List<PlotSignalConfig> { new PlotSignalConfig { Name = "T", Component = "oven", Port = "temp" } },
                    tmp);

                var reloaded = PlotPresetStore.LoadAll(tmp);
                var mine = Assert.Single(reloaded, p => !p.IsBuiltIn && p.Name == "MyThermalView");
                Assert.Equal("stacked", mine.Settings.Layout);
                Assert.Equal("Thermal", mine.Settings.Title);
                Assert.Single(mine.Signals);

                Assert.True(PlotPresetStore.DeleteUserPreset("MyThermalView", tmp));
                Assert.False(PlotPresetStore.DeleteUserPreset("Default (Multi-Axis, 4/graph)", tmp));
                Assert.DoesNotContain(PlotPresetStore.LoadAll(tmp), p => p.Name == "MyThermalView");
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        [Fact]
        public void PlotSignalsForm_UpdatesGroupPreviewAndLayoutControlsOnShow()
        {
            StaTestRunner.Run(() =>
            {
                using var dCanvas = new DesignCanvas();
                using var dPalette = new ComponentPalette();
                var manager = new CanvasManager(dCanvas, dPalette);

                var desc = new ComponentDescriptor
                {
                    Name = "MultiOut",
                    Type = "OvenChamber",
                    OutputPorts = new[] { "p1", "p2", "p3", "p4", "p5" },
                };
                manager.AddComponent(desc, new Point(20, 20));
                var comp = manager.GetAllComponents()[0];
                comp.InstanceName = "m1";

                using var dlg = new PlotSignalsForm(manager, null, new PlotSettingsConfig { Layout = "multiaxis", MaxPerGraph = 4, BalanceGraphs = false });
                dlg.Show();

                var okBtn = Assert.IsType<System.Windows.Forms.Button>(dlg.Controls.Find("btnPlotSignalsOk", true)[0]);
                var cancelBtn = Assert.IsType<System.Windows.Forms.Button>(dlg.Controls.Find("btnPlotSignalsCancel", true)[0]);
                Assert.True(dlg.ClientRectangle.Contains(dlg.RectangleToClient(okBtn.RectangleToScreen(okBtn.ClientRectangle))));
                Assert.True(dlg.ClientRectangle.Contains(dlg.RectangleToClient(cancelBtn.RectangleToScreen(cancelBtn.ClientRectangle))));

                var grid = Assert.IsType<System.Windows.Forms.DataGridView>(dlg.Controls.Find("gridSignals", true)[0]);
                var btnAll = Assert.IsType<System.Windows.Forms.Button>(dlg.Controls.Find("btnPlotAllOutputs", true)[0]);
                btnAll.PerformClick(); // All Outputs -> 5 enabled

                var cmbLayout = Assert.IsType<System.Windows.Forms.ComboBox>(dlg.Controls.Find("cmbPlotLayout", true)[0]);
                var chkBalance = Assert.IsType<System.Windows.Forms.CheckBox>(dlg.Controls.Find("chkPlotBalance", true)[0]);
                chkBalance.Checked = true;
                Assert.Equal("#3 (G1)", Convert.ToString(grid.Rows[2].Cells["colGroup"].Value));
                Assert.Equal("#4 (G2)", Convert.ToString(grid.Rows[3].Cells["colGroup"].Value));

                cmbLayout.SelectedItem = "stacked";
                Assert.Equal("#1 (Row 1)", Convert.ToString(grid.Rows[0].Cells["colGroup"].Value));
                Assert.Equal("#5 (Row 5)", Convert.ToString(grid.Rows[4].Cells["colGroup"].Value));

                okBtn.PerformClick();
                Assert.NotNull(dlg.ResultSettings);
                Assert.Equal("stacked", dlg.ResultSettings.Layout);
                Assert.True(dlg.ResultSettings.BalanceGraphs);
            });
        }

        [Fact]
        public void LivePlotMonitorForm_ApplyPlotConfig_SupportsBalancedAndOverlayModes()
        {
            var balanced = LivePlotMonitorForm.SplitGroups(5, 4, balance: true);
            Assert.Equal(2, balanced.Count);
            Assert.Equal(3, balanced[0].Count);
            Assert.Equal(2, balanced[1].Count);

            var tmpPng = Path.Combine(Path.GetTempPath(), "psb_mon_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            try
            {
                using var monitor = new LivePlotMonitorForm("test");
                monitor.ApplyPlotConfig(
                    new PlotSettingsConfig { Layout = "overlay", MaxPerGraph = 2, BalanceGraphs = true, ShowGrid = false },
                    new List<PlotSignalConfig> { new PlotSignalConfig { Name = "s1", Color = "#0088FF", YMin = 0, YMax = 100 } });

                Assert.Equal("overlay", monitor.CurrentLayoutMode);
                Assert.Equal(2, monitor.CurrentMaxPerGraph);
                Assert.True(monitor.CurrentBalanceGraphs);
                Assert.False(monitor.StackedAxes);

                monitor.PushLiveJson("{\"t\":0.0,\"t_end\":1.0,\"pct\":0,\"signals\":{\"s1\":10.0,\"s2\":20.0}}", refreshUi: false);
                monitor.PushLiveJson("{\"t\":1.0,\"t_end\":1.0,\"pct\":100,\"signals\":{\"s1\":50.0,\"s2\":40.0}}", refreshUi: false);
                Assert.True(monitor.SaveWaveformPng(tmpPng, 640, 360));
                Assert.True(new FileInfo(tmpPng).Length > 1000);
            }
            finally { try { File.Delete(tmpPng); } catch { } }
        }

        [Fact]
        public void BuildCanvasBadges_AssignsGraphAndRowNumbersAcrossLayouts()
        {
            using var dCanvas = new DesignCanvas();
            using var dPalette = new ComponentPalette();
            var manager = new CanvasManager(dCanvas, dPalette);

            var sigs = new List<PlotSignalConfig>
            {
                new PlotSignalConfig { Name = "s1", Component = "c1", Port = "p1", Enabled = true, Color = "#FF0000" },
                new PlotSignalConfig { Name = "s2", Component = "c1", Port = "p2", Enabled = true, Color = "#00FF00" },
                new PlotSignalConfig { Name = "s3", Component = "c2", Port = "p1", Enabled = true, Color = "#0000FF" },
                new PlotSignalConfig { Name = "s4", Component = "c2", Port = "p2", Enabled = true, Color = "#112233" },
                new PlotSignalConfig { Name = "s5", Component = "c3", Port = "p1", Enabled = true, Color = "#445566" },
                new PlotSignalConfig { Name = "off", Component = "c3", Port = "p2", Enabled = false, Color = "#777777" },
            };

            var multiBadges = PlotSignalCatalog.BuildCanvasBadges(
                manager,
                sigs,
                new PlotSettingsConfig { Layout = "multiaxis", MaxPerGraph = 4, BalanceGraphs = true });
            Assert.Equal(5, multiBadges.Count);
            Assert.Equal("G1#1", multiBadges[0].BadgeText);
            Assert.Equal("G1#3", multiBadges[2].BadgeText);
            Assert.Equal("G2#4", multiBadges[3].BadgeText);
            Assert.Equal("G2#5", multiBadges[4].BadgeText);

            var stackedBadges = PlotSignalCatalog.BuildCanvasBadges(
                manager,
                sigs,
                new PlotSettingsConfig { Layout = "stacked" });
            Assert.Equal("R1", stackedBadges[0].BadgeText);
            Assert.Equal("R5", stackedBadges[4].BadgeText);

            var overlayBadges = PlotSignalCatalog.BuildCanvasBadges(
                manager,
                sigs,
                new PlotSettingsConfig { Layout = "overlay" });
            Assert.Equal("#1", overlayBadges[0].BadgeText);
            Assert.Equal("#5", overlayBadges[4].BadgeText);
        }

        [Fact]
        public void DesignCanvas_SetActiveBadgesFocusAndContextToggle_WorksEndToEnd()
        {
            StaTestRunner.Run(() =>
            {
                using var dCanvas = new DesignCanvas { Size = new Size(800, 600) };
                using var dPalette = new ComponentPalette();
                var manager = new CanvasManager(dCanvas, dPalette);

                var pidDesc = new ComponentDescriptor { Name = "PID", Type = "PIDController", OutputPorts = new[] { "control" } };
                var ovenDesc = new ComponentDescriptor { Name = "Oven", Type = "OvenChamber", InputPorts = new[] { "heat" }, OutputPorts = new[] { "oven_current_temp", "boiler_temp" } };
                manager.AddComponent(pidDesc, new Point(40, 40));
                manager.AddComponent(ovenDesc, new Point(260, 40));
                var cPid = manager.GetAllComponents()[0];
                var cOven = manager.GetAllComponents()[1];
                cPid.InstanceName = "pid";
                cOven.InstanceName = "oven";
                var conn = new Connection { StartComponent = cPid, StartPort = "control", EndComponent = cOven, EndPort = "heat" };
                dCanvas.AddConnection(conn);

                // Toggle an unwired port ON, then toggle wired port OFF
                bool added = PlotSignalCatalog.ToggleSignalSelection(manager, "oven", "boiler_temp", "outputs");
                Assert.True(added);
                bool disabled = PlotSignalCatalog.ToggleSignalSelection(manager, "pid", "control", "outputs");
                Assert.False(disabled);

                var badges = PlotSignalCatalog.BuildCanvasBadges(manager);
                dCanvas.SetActivePlotBadges(badges);
                Assert.Single(dCanvas.ActivePlotBadges);
                Assert.Equal("oven", dCanvas.ActivePlotBadges[0].Component);
                Assert.Equal("boiler_temp", dCanvas.ActivePlotBadges[0].Port);

                // Focus highlight sets target component & port and clears cleanly
                dCanvas.SetFocusedPlotSignal("oven", "boiler_temp", "outputs", Color.Gold);
                Assert.Equal("oven", dCanvas.FocusedPlotComponent);
                Assert.Equal("boiler_temp", dCanvas.FocusedPlotPort);
                dCanvas.ClearFocusedPlotSignal();
                Assert.Null(dCanvas.FocusedPlotComponent);

                // Paint both canvas and component with badges safely
                using var bmp = new Bitmap(800, 600);
                dCanvas.DrawToBitmap(bmp, new Rectangle(0, 0, 800, 600));

                // Right-click Toggle signal menu item exists and populates cleanly on selected connection
                manager.SelectConnection(conn);
                var menu = dCanvas.ContextMenuStrip!;
                var toggleItem = Assert.IsType<System.Windows.Forms.ToolStripMenuItem>(menu.Items["MenuTogglePlotSignal"]);
                Assert.NotNull(toggleItem);
            });
        }

        [Fact]
        public void AreEquivalentSubsystemAlias_And_PlotSignalsForm_DeduplicatesBoundaryInternalAlias()
        {
            Assert.True(PlotSignalCatalog.AreEquivalentSubsystemAlias(
                new PlotSignalConfig { Component = "oven", Port = "Controller Box.heater_middle_duty", Section = "outputs" },
                new PlotSignalConfig { Component = "oven/controller box", Port = "heater_middle_duty", Section = "outputs" }));
            Assert.True(PlotSignalCatalog.AreEquivalentSubsystemAlias(
                new PlotSignalConfig { Component = "outer/mid/leaf", Port = "output", Section = "outputs" },
                new PlotSignalConfig { Component = "outer", Port = "mid.leaf.output", Section = "outputs" }));
            Assert.False(PlotSignalCatalog.AreEquivalentSubsystemAlias(
                new PlotSignalConfig { Component = "oven", Port = "Controller Box.heater_middle_duty", Section = "outputs" },
                new PlotSignalConfig { Component = "oven/controller box", Port = "heater_top_duty", Section = "outputs" }));
            Assert.False(PlotSignalCatalog.AreEquivalentSubsystemAlias(
                new PlotSignalConfig { Component = "oven", Port = "Controller Box.heater_middle_duty", Section = "inputs" },
                new PlotSignalConfig { Component = "oven/controller box", Port = "heater_middle_duty", Section = "outputs" }));

            var tmpRoot = Path.Combine(Path.GetTempPath(), "psb_alias_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpRoot);
            var prevCwd = Directory.GetCurrentDirectory();
            try
            {
                var gainDesc = new ComponentDescriptor
                {
                    Name = "Gain",
                    Type = "Gain",
                    InputPorts = new[] { "input" },
                    OutputPorts = new[] { "output" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "gain", Type = "float", DefaultValue = 2.0 },
                    },
                };
                var srcProjPath = Path.Combine(tmpRoot, "alias_sub.psbproj");
                StaTestRunner.Run(() =>
                {
                    using var dc = new DesignCanvas();
                    using var dp = new ComponentPalette();
                    var mgr = new CanvasManager(dc, dp);
                    mgr.AddComponent(gainDesc, new Point(40, 40));
                    mgr.AddComponent(gainDesc, new Point(220, 40));
                    var comps = mgr.GetAllComponents();
                    comps[0].InstanceName = "gain_a";
                    comps[1].InstanceName = "gain_b";
                    var v2 = mgr.SaveModel().FromCanvasModel("AliasSub");
                    ProjectArchive.Save(srcProjPath, v2, new ProjectArchive.ArchiveOptions
                    {
                        IncludeComponents = false,
                        IncludeGenerated = false,
                        IncludeFmu = false,
                        IncludeRunHistory = false,
                    });
                });

                var subDir = Path.Combine(tmpRoot, "user_components", "AliasSub");
                SubsystemExporter.Export(srcProjPath, "AliasSub", subDir, version: "1.0.0", description: "Alias sub");
                Directory.SetCurrentDirectory(tmpRoot);

                StaTestRunner.Run(() =>
                {
                    using var parentCanvas = new DesignCanvas();
                    using var parentPalette = new ComponentPalette();
                    foreach (var sd in SubsystemComponentScanner.LoadSubsystemDescriptors(tmpRoot))
                        parentPalette.AddComponent(sd);
                    var subDesc = parentPalette.AvailableComponents.First(d => d.Name == "AliasSub");

                    var parentMgr = new CanvasManager(parentCanvas, parentPalette);
                    parentMgr.AddComponent(subDesc, new Point(100, 100));
                    parentMgr.GetAllComponents()[0].InstanceName = "sub1";

                    // Boundary port sub1|gain_a.output is auto-checked on unwired subsystem.
                    // Toggling sub1/gain_a|output ON in PlotSignalsForm must automatically uncheck the duplicate boundary row.
                    using var dlg = new PlotSignalsForm(parentMgr, null, new PlotSettingsConfig { Layout = "multiaxis", MaxPerGraph = 4 });
                    dlg.Show();

                    var grid = Assert.IsType<System.Windows.Forms.DataGridView>(dlg.Controls.Find("gridSignals", true)[0]);
                    int boundaryRowIdx = -1;
                    int internalRowIdx = -1;
                    for (int i = 0; i < grid.Rows.Count; i++)
                    {
                        var comp = Convert.ToString(grid.Rows[i].Cells["colComp"].Value);
                        var port = Convert.ToString(grid.Rows[i].Cells["colPort"].Value);
                        if (comp == "sub1" && port == "gain_a.output")
                            boundaryRowIdx = i;
                        if (comp == "sub1/gain_a" && port == "output")
                            internalRowIdx = i;
                    }
                    Assert.True(boundaryRowIdx >= 0);
                    Assert.True(internalRowIdx >= 0);
                    Assert.True(Convert.ToBoolean(grid.Rows[boundaryRowIdx].Cells["colEnabled"].Value));

                    grid.Rows[internalRowIdx].Cells["colEnabled"].Value = true;
                    Assert.False(Convert.ToBoolean(grid.Rows[boundaryRowIdx].Cells["colEnabled"].Value));

                    // Even if another output is enabled, total distinct signals stays <= 4 on G1
                    int okIdx = grid.Rows.Cast<System.Windows.Forms.DataGridViewRow>()
                        .First(r => Convert.ToString(r.Cells["colComp"].Value) == "sub1" &&
                                    Convert.ToString(r.Cells["colPort"].Value) == "gain_b.output").Index;
                    grid.Rows[okIdx].Cells["colEnabled"].Value = true;

                    var okBtn = Assert.IsType<System.Windows.Forms.Button>(dlg.Controls.Find("btnPlotSignalsOk", true)[0]);
                    okBtn.PerformClick();
                    Assert.Equal(2, dlg.ResultSignals!.Count(s => s.Enabled));
                });
            }
            finally
            {
                Directory.SetCurrentDirectory(prevCwd);
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        [Fact]
        public void FourMixedSubsystemSignals_KeepSingleMultiAxisGraphAcrossLiveAndPngRender()
        {
            var sizes = PlotSignalCatalog.ComputeSplitSizes(4, 4, false);
            Assert.Single(sizes);
            Assert.Equal(4, sizes[0]);

            var groups = LivePlotMonitorForm.SplitGroups(4, LivePlotMonitorForm.MaxSignalsPerGraph, false);
            Assert.Single(groups);
            Assert.Equal(new[] { 0, 1, 2, 3 }, groups[0]);

            using var dCanvas = new DesignCanvas();
            using var dPalette = new ComponentPalette();
            var manager = new CanvasManager(dCanvas, dPalette);

            var fourMixedSignals = new List<PlotSignalConfig>
            {
                new PlotSignalConfig { Name = "oven_top", Component = "oven", Port = "Controller Box.heater_middle_duty", Enabled = true, Color = "#FF5733" },
                new PlotSignalConfig { Name = "oven_bot", Component = "oven", Port = "Controller Box.heater_bottom_duty", Enabled = true, Color = "#33FF57" },
                new PlotSignalConfig { Name = "oven_fan", Component = "oven", Port = "Controller Box.fan_duty", Enabled = true, Color = "#3357FF" },
                new PlotSignalConfig { Name = "inner_top", Component = "oven/controller box", Port = "heater_top_duty", Enabled = true, Color = "#F333FF" },
            };

            var badges = PlotSignalCatalog.BuildCanvasBadges(manager, fourMixedSignals, new PlotSettingsConfig());
            Assert.Equal(4, badges.Count);
            Assert.All(badges, b => Assert.StartsWith("G1#", b.BadgeText));

            var tmpPng = Path.Combine(Path.GetTempPath(), "psb_4sig_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            try
            {
                using var monitor = new LivePlotMonitorForm("4-mixed");
                monitor.ApplyPlotConfig(new PlotSettingsConfig { Layout = "multiaxis", MaxPerGraph = 4, BalanceGraphs = false }, fourMixedSignals);
                monitor.PushLiveJson("{\"t\":0.0,\"t_end\":1.0,\"pct\":0,\"signals\":{\"oven_top\":0.1,\"oven_bot\":0.2,\"oven_fan\":0.3,\"inner_top\":0.4}}", refreshUi: false);
                monitor.PushLiveJson("{\"t\":1.0,\"t_end\":1.0,\"pct\":100,\"signals\":{\"oven_top\":0.8,\"oven_bot\":0.5,\"oven_fan\":0.9,\"inner_top\":1.0}}", refreshUi: false);
                Assert.True(monitor.SaveWaveformPng(tmpPng, 800, 400));
                Assert.True(new FileInfo(tmpPng).Length > 1000);
            }
            finally { try { File.Delete(tmpPng); } catch { } }
        }
    }
}
