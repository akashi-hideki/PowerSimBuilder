using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace PowerSimBuilder.Tests
{
    public class SubsystemTabWorkspaceTests
    {
        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "PowerSimBuilder.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate repository root.");
        }

        [Fact]
        public void TryReconstructCanvasModelFromDemoMain_ParsesOvenControllerLegacyFiles()
        {
            var repoRoot = FindRepoRoot();
            var demoPath = Path.Combine(repoRoot, "user_components", "OvenController", "demo_main.py");
            Assert.True(File.Exists(demoPath), "Expected OvenController/demo_main.py sample");

            var descriptors = new List<ComponentDescriptor>
            {
                new ComponentDescriptor
                {
                    Name = "PID Controller",
                    Type = "PIDController",
                    InputPorts = new[] { "setpoint", "measured" },
                    OutputPorts = new[] { "control", "error" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "kp", Type = "float", DefaultValue = 1.0 },
                        new ParameterDescriptor { Name = "anti_windup", Type = "bool", DefaultValue = true },
                    },
                },
                new ComponentDescriptor
                {
                    Name = "OvenChamber",
                    Type = "OvenChamber",
                    InputPorts = new[] { "heater_top_duty", "heater_bottom_duty", "fan_duty" },
                    OutputPorts = new[] { "oven_current_temp", "thermistor_top" },
                },
            };

            bool ok = SubsystemSourceResolver.TryReconstructCanvasModelFromDemoMain(
                demoPath, descriptors, out var model, out var tEnd, out var err);

            Assert.True(ok, err);
            Assert.Equal(5.0, tEnd, 3);
            Assert.Equal(2, model.Components.Count);
            Assert.Equal(2, model.Connections.Count);

            var pid = Assert.Single(model.Components, c => c.InstanceName == "pid controller");
            Assert.Equal("PIDController", pid.Descriptor.Type);
            Assert.Equal(0.01, Convert.ToDouble(pid.Parameters["kp"]), 6);
            Assert.False(Convert.ToBoolean(pid.Parameters["anti_windup"]));

            var oven = Assert.Single(model.Components, c => c.InstanceName == "ovenchamber");
            Assert.Equal("OvenChamber", oven.Descriptor.Type);
            Assert.Equal(1000, Convert.ToInt32(oven.Parameters["heater_power_max"]));
        }

        [Fact]
        public void DesignCanvas_DoubleClickSubsystem_FiresOpenEventsInsteadOfPythonEditor()
        {
            StaTestRunner.Run(() =>
            {
                using var canvas = new DesignCanvas();
                var subDesc = new ComponentDescriptor
                {
                    Name = "MiniLoop",
                    Type = "Subsystem",
                    InputPorts = new[] { "in1" },
                    OutputPorts = new[] { "out1" },
                };
                canvas.AddComponent(subDesc, new Point(50, 50));
                var comp = Assert.Single(canvas.Components);

                ComponentControl openedComp = null;
                string openedName = null;
                canvas.OpenSubsystemComponentRequested += (_, c) => openedComp = c;
                canvas.OpenSubsystemRequested += (_, n) => openedName = n;

                var m = typeof(DesignCanvas).GetMethod(
                    "ComponentControl_DoubleClicked",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.NotNull(m);
                m.Invoke(canvas, new object[] { comp, EventArgs.Empty });

                Assert.Same(comp, openedComp);
                Assert.Equal("MiniLoop", openedName);
            });
        }

        [Fact]
        public void ComponentControl_ApplyUpdatedDescriptor_PreservesParamsAndDropsStaleWires()
        {
            StaTestRunner.Run(() =>
            {
                using var canvas = new DesignCanvas();
                var v1 = new ComponentDescriptor
                {
                    Name = "SubX",
                    Type = "Subsystem",
                    InputPorts = new[] { "u1", "u_old" },
                    OutputPorts = new[] { "y1" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "k", Type = "float", DefaultValue = 1.0 },
                        new ParameterDescriptor { Name = "removed_p", Type = "float", DefaultValue = 9.0 },
                    },
                };
                var sinkDesc = new ComponentDescriptor
                {
                    Name = "Sink",
                    Type = "Gain",
                    InputPorts = new[] { "input", "input2" },
                    OutputPorts = new[] { "output" },
                };

                canvas.AddComponent(sinkDesc, new Point(20, 20));
                canvas.AddComponent(v1, new Point(220, 20));
                var src = canvas.Components[0];
                var sub = canvas.Components[1];
                sub.Parameters["k"] = 3.25;

                canvas.AddConnection(new Connection { StartComponent = src, StartPort = "output", EndComponent = sub, EndPort = "u1" });
                canvas.AddConnection(new Connection { StartComponent = src, StartPort = "output", EndComponent = sub, EndPort = "u_old" });
                Assert.Equal(2, canvas.Connections.Count);

                var v2 = new ComponentDescriptor
                {
                    Name = "SubX",
                    Type = "Subsystem",
                    InputPorts = new[] { "u1", "u_new" },
                    OutputPorts = new[] { "y1", "y2" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "k", Type = "float", DefaultValue = 1.0 },
                        new ParameterDescriptor { Name = "added_p", Type = "float", DefaultValue = 4.5 },
                    },
                };

                sub.ApplyUpdatedDescriptor(v2);
                canvas.RemoveInvalidConnectionsForComponent(sub);

                Assert.Equal(3.25, Convert.ToDouble(sub.Parameters["k"]), 4);
                Assert.Equal(4.5, Convert.ToDouble(sub.Parameters["added_p"]), 4);
                Assert.False(sub.Parameters.ContainsKey("removed_p"));
                var remaining = Assert.Single(canvas.Connections);
                Assert.Equal("u1", remaining.EndPort);
            });
        }

        [Fact]
        public void MainForm_DoubleClickSubsystem_OpensTab_RunsSimulation_AndSyncsBackToParent()
        {
            var repoRoot = FindRepoRoot();
            var prevCwd = Directory.GetCurrentDirectory();
            var tmpRoot = Path.Combine(Path.GetTempPath(), "psb_subtab_e2e_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpRoot);

            try
            {
                // Copy tools/ so SubsystemExporter resolves tools/export_subsystem.py and src/python_runtime/
                // cleanly even from temp CWD (AppContext.BaseDirectory walks up to repo root too).
                Directory.CreateDirectory(Path.Combine(tmpRoot, "user_components"));

                // 1. Build and export a small 2-block subsystem ("GainSub") with source_project.psbproj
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
                var lagDesc = new ComponentDescriptor
                {
                    Name = "FirstOrderLag",
                    Type = "FirstOrderLag",
                    InputPorts = new[] { "input" },
                    OutputPorts = new[] { "output" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "time_constant", Type = "float", DefaultValue = 1.0 },
                        new ParameterDescriptor { Name = "initial_output", Type = "float", DefaultValue = 0.0 },
                    },
                };

                var srcProjPath = Path.Combine(tmpRoot, "sub_source.psbproj");
                StaTestRunner.Run(() =>
                {
                    using var dCanvas = new DesignCanvas();
                    using var dPalette = new ComponentPalette();
                    var mgr = new CanvasManager(dCanvas, dPalette);
                    mgr.AddComponent(gainDesc, new Point(50, 50));
                    mgr.AddComponent(lagDesc, new Point(250, 50));
                    var comps = mgr.GetAllComponents();
                    comps[0].InstanceName = "gain1";
                    comps[0].Parameters["gain"] = 2.0;
                    comps[1].InstanceName = "lag1";
                    mgr.AddConnection(comps[0], "output", comps[1], "input");

                    var v2 = mgr.SaveModel().FromCanvasModel("GainSubSource");
                    v2.Metadata.TEnd = 3.0;
                    ProjectArchive.Save(srcProjPath, v2, new ProjectArchive.ArchiveOptions
                    {
                        IncludeComponents = false,
                        IncludeGenerated = false,
                        IncludeFmu = false,
                        IncludeRunHistory = false,
                    });
                });

                var exportedSubDir = Path.Combine(tmpRoot, "user_components", "GainSub");
                SubsystemExporter.Export(srcProjPath, "GainSub", exportedSubDir, version: "1.0.0", description: "Test gain+lag");
                Assert.True(File.Exists(Path.Combine(exportedSubDir, "source_project.psbproj")));

                Directory.SetCurrentDirectory(tmpRoot);

                StaTestRunner.Run(() =>
                {
                    using var form = new MainForm { Test_SuppressModalDialogs = true };
                    // Initialize controls/tabs cleanly without requiring visible focus on headless CI
                    var onLoad = typeof(MainForm).GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    onLoad!.Invoke(form, new object[] { EventArgs.Empty });

                    Assert.Equal(1, form.Test_GetOpenTabCount());
                    Assert.True(form.Test_IsActiveTabRoot());

                    var palette = form.Controls.Find("componentPalette1", true).FirstOrDefault() as ComponentPalette
                        ?? GetField<ComponentPalette>(form, "componentPalette1");
                    var subDesc = palette.AvailableComponents.FirstOrDefault(d => d.Name == "GainSub");
                    Assert.NotNull(subDesc);

                    var rootCanvas = GetField<DesignCanvas>(form, "designCanvas1");
                    rootCanvas.AddComponent(subDesc, new Point(120, 120));
                    var subInstance = Assert.Single(rootCanvas.Components);
                    subInstance.InstanceName = "gain_sub_1";

                    // 2. Double-clicking Subsystem block on Canvas opens a new tab (count 1 -> 2)
                    form.Test_DoubleClickComponent(subInstance);
                    Assert.Equal(2, form.Test_GetOpenTabCount());
                    Assert.False(form.Test_IsActiveTabRoot());
                    Assert.Contains("GainSub", form.Test_GetActiveTabTitle());

                    // Double-clicking the same subsystem again focuses existing tab without duplicating
                    form.Test_SwitchToRootTab();
                    Assert.True(form.Test_IsActiveTabRoot());
                    form.Test_DoubleClickComponent(subInstance);
                    Assert.Equal(2, form.Test_GetOpenTabCount());
                    Assert.False(form.Test_IsActiveTabRoot());

                    // 3. Subsystem tab holds internal components & supports simulation generation in its own workspace
                    var subManager = GetField<CanvasManager>(form, "_canvasManager");
                    var subComps = subManager.GetAllComponents();
                    Assert.Equal(2, subComps.Count);
                    Assert.Single(subManager.Connections);

                    var subSimPath = Path.Combine(tmpRoot, "sub_sim_out.py");
                    form.Test_GenerateSimulation(subSimPath);
                    Assert.True(File.Exists(subSimPath));
                    var subSimCode = File.ReadAllText(subSimPath);
                    Assert.Contains("Gain(", subSimCode);
                    Assert.Contains("FirstOrderLag(", subSimCode);

                    // 4. Edit parameter inside subsystem tab and Apply/Update back to palette & parent tab
                    var gainCtrl = subComps.First(c => c.Descriptor.Type == "Gain");
                    gainCtrl.Parameters["gain"] = 7.5;
                    subManager.IsModified = true;
                    Assert.True(form.Test_ApplyActiveSubsystemTab());

                    var metaAfter = SubsystemExporter.LoadSavedMetadata(exportedSubDir);
                    Assert.Equal("1.0.1", metaAfter.Version);

                    // Closing subsystem tab returns cleanly to Root tab
                    Assert.True(form.Test_CloseActiveSubsystemTab(forceDiscard: true));
                    Assert.Equal(1, form.Test_GetOpenTabCount());
                    Assert.True(form.Test_IsActiveTabRoot());
                });
            }
            finally
            {
                Directory.SetCurrentDirectory(prevCwd);
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        [Fact]
        public void MainForm_DoubleClickLegacySubsystemWithoutSourceProject_ReconstructsTab()
        {
            var repoRoot = FindRepoRoot();
            var prevCwd = Directory.GetCurrentDirectory();
            var srcOvenDir = Path.Combine(repoRoot, "user_components", "OvenController");
            Assert.True(File.Exists(Path.Combine(srcOvenDir, "demo_main.py")));

            var tmpRoot = Path.Combine(Path.GetTempPath(), "psb_legacy_subtab_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpRoot);
            try
            {
                var subDir = Path.Combine(tmpRoot, "user_components", "OvenController");
                Directory.CreateDirectory(subDir);
                File.Copy(Path.Combine(srcOvenDir, "subsystem.py"), Path.Combine(subDir, "subsystem.py"));
                File.Copy(Path.Combine(srcOvenDir, "subsystem.yaml"), Path.Combine(subDir, "subsystem.yaml"));
                File.Copy(Path.Combine(srcOvenDir, "demo_main.py"), Path.Combine(subDir, "demo_main.py"));

                Directory.SetCurrentDirectory(tmpRoot);
                StaTestRunner.Run(() =>
                {
                    using var form = new MainForm { Test_SuppressModalDialogs = true };
                    var onLoad = typeof(MainForm).GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    onLoad!.Invoke(form, new object[] { EventArgs.Empty });

                    var palette = GetField<ComponentPalette>(form, "componentPalette1");
                    var ovenDesc = palette.AvailableComponents.FirstOrDefault(d => d.Name == "OvenController");
                    Assert.NotNull(ovenDesc);

                    var rootCanvas = GetField<DesignCanvas>(form, "designCanvas1");
                    rootCanvas.AddComponent(ovenDesc, new Point(100, 100));
                    var inst = Assert.Single(rootCanvas.Components);

                    form.Test_DoubleClickComponent(inst);
                    Assert.Equal(2, form.Test_GetOpenTabCount());
                    Assert.False(form.Test_IsActiveTabRoot());
                    Assert.Contains("OvenController", form.Test_GetActiveTabTitle());

                    var subMgr = GetField<CanvasManager>(form, "_canvasManager");
                    Assert.Equal(2, subMgr.GetAllComponents().Count);
                    Assert.Equal(2, subMgr.Connections.Count);

                    Assert.True(form.Test_CloseActiveSubsystemTab(forceDiscard: true));
                    Assert.Equal(1, form.Test_GetOpenTabCount());
                });
            }
            finally
            {
                Directory.SetCurrentDirectory(prevCwd);
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        private static T GetField<T>(object obj, string fieldName) where T : class
        {
            var f = obj.GetType().GetField(
                fieldName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return f?.GetValue(obj) as T;
        }
    }
}
