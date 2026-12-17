using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using PowerSimBuilder;
using Xunit;

namespace PowerSimBuilder.Tests.Simulation
{
    public class ProjectSimulationWorkspaceTests
    {
        private static string NewTempRoot()
        {
            var dir = Path.Combine(Path.GetTempPath(), "psb_ws_test_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void ForProjectFile_IsolatesProjectsAndShadowsExamples()
        {
            var tmp = NewTempRoot();
            try
            {
                var projA = Path.Combine(tmp, "Alpha.psbproj");
                var projB = Path.Combine(tmp, "Beta.psbproj");
                var wsA = ProjectSimulationWorkspace.ForProjectFile(projA, tmp);
                var wsB = ProjectSimulationWorkspace.ForProjectFile(projB, tmp);

                Assert.NotEqual(wsA.MainScriptPath, wsB.MainScriptPath);
                Assert.EndsWith(Path.Combine("Alpha", "generated", "demo_main.py"), wsA.MainScriptPath);
                Assert.EndsWith(Path.Combine("Beta", "generated", "demo_main.py"), wsB.MainScriptPath);

                var samplePath = Path.Combine(tmp, "examples", "demos", "SampleSim.psbproj");
                var wsSample = ProjectSimulationWorkspace.ForProjectFile(samplePath, tmp);
                Assert.StartsWith(Path.Combine(tmp, "projects", "_samples"), wsSample.RootDir);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void CanvasHashAndEditDetection_DetectsChangesAndPreservesLocalEdits()
        {
            var tmp = NewTempRoot();
            try
            {
                var ws = ProjectSimulationWorkspace.ForProjectFile(Path.Combine(tmp, "Heater.psbproj"), tmp);
                ws.EnsureDirectories();
                using var dCanvas = new DesignCanvas();
                using var dPalette = new ComponentPalette();
                var canvas = new CanvasManager(dCanvas, dPalette);
                var desc = new ComponentDescriptor
                {
                    Name = "Gain",
                    Type = "Gain",
                    InputPorts = new[] { "in" },
                    OutputPorts = new[] { "out" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "gain", Type = "double", DefaultValue = 2.0 },
                    },
                };
                canvas.AddComponent(desc, new Point(100, 100));
                File.WriteAllText(ws.MainScriptPath, "from python_runtime.live_plot import LivePlotSession\n# v1 generated\nprint('v1')\n");
                ws.UpdateGenerationManifest(canvas, 10.0, ws.MainScriptPath);

                Assert.True(ws.ShouldReuseSavedScript(canvas, 10.0, out bool canvasChanged, out bool hasLocalEdits));
                Assert.False(canvasChanged);
                Assert.False(hasLocalEdits);

                // Hand edit
                File.WriteAllText(ws.MainScriptPath, "from python_runtime.live_plot import LivePlotSession\n# v1 edited by user\nprint('custom')\n");
                Assert.True(ws.ShouldReuseSavedScript(canvas, 10.0, out canvasChanged, out hasLocalEdits));
                Assert.False(canvasChanged);
                Assert.True(hasLocalEdits);

                // Canvas TEnd changes -> detected as canvasChanged while keeping hasLocalEdits=true
                Assert.False(ws.ShouldReuseSavedScript(canvas, 25.0, out canvasChanged, out hasLocalEdits));
                Assert.True(canvasChanged);
                Assert.True(hasLocalEdits);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void RecordRunCompletion_And_RestoreRunSnapshot_ReproduceExactRun()
        {
            var tmp = NewTempRoot();
            try
            {
                var ws = ProjectSimulationWorkspace.ForProjectFile(Path.Combine(tmp, "Repro.psbproj"), tmp);
                ws.EnsureDirectories();

                // Run 1
                File.WriteAllText(ws.MainScriptPath, "# run1\nx = 1\n");
                File.WriteAllBytes(ws.LatestPlotPath, new byte[] { 1, 2, 3, 4 });
                ws.UpdateGenerationManifest(null, 5.0, ws.MainScriptPath);
                var snap1 = ws.RecordRunCompletion(true, 0, 5.0, ws.MainScriptPath, "run1");

                System.Threading.Thread.Sleep(25);

                // Run 2 (user edited)
                File.WriteAllText(ws.MainScriptPath, "# run2 edited\nx = 2\n");
                File.WriteAllBytes(ws.LatestPlotPath, new byte[] { 9, 9, 9, 9 });
                var snap2 = ws.RecordRunCompletion(false, 1, 12.0, ws.MainScriptPath, "run2");

                var list = ws.ListRunSnapshots();
                Assert.True(list.Count >= 2);

                // Restore Run 1
                Assert.True(ws.RestoreRunSnapshot(snap1));
                Assert.Contains("x = 1", File.ReadAllText(ws.MainScriptPath));
                Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(ws.LatestPlotPath));
                Assert.True(Directory.Exists(snap2));

                // Pre-restore backup of Run 2 was saved automatically
                Assert.Contains(ws.ListRunSnapshots(), s => s.SnapshotId.Contains("pre_restore_backup"));
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void DraftMigration_And_ProjectArchive_PreserveGeneratedAndHistory()
        {
            var tmp = NewTempRoot();
            try
            {
                var draft = ProjectSimulationWorkspace.CreateDraft("draft1", tmp);
                draft.EnsureDirectories();
                File.WriteAllText(draft.MainScriptPath, "# draft script\n");
                File.WriteAllText(Path.Combine(draft.GeneratedDir, "Ctrl_powersim.py"), "def build_runtime(): pass\n");
                draft.UpdateGenerationManifest(null, 8.0, draft.MainScriptPath);
                draft.RecordRunCompletion(true, 0, 8.0, draft.MainScriptPath, "initial");

                var psbPath = Path.Combine(tmp, "SavedProj.psbproj");
                var savedWs = ProjectSimulationWorkspace.ForProjectFile(psbPath, tmp);
                savedWs.MigrateFrom(draft);

                Assert.True(File.Exists(savedWs.MainScriptPath));
                Assert.True(File.Exists(Path.Combine(savedWs.GeneratedDir, "Ctrl_powersim.py")));
                Assert.NotEmpty(savedWs.ListRunSnapshots());

                var project = new ProjectFileV2
                {
                    Metadata = new ProjectMetadata { Name = "SavedProj", TEnd = 8.0 },
                };
                ProjectArchive.SaveAndExpand(psbPath, project, new ProjectArchive.ArchiveOptions
                {
                    IncludeComponents = true,
                    IncludeGenerated = true,
                    IncludeRunHistory = true,
                    IncludeFmu = false,
                    GeneratedSourceDir = savedWs.GeneratedDir,
                    RunsSourceDir = savedWs.RunsDir,
                });

                var extractDir = Path.Combine(tmp, "reloaded");
                var (loaded, outDir) = ProjectArchive.Load(psbPath, extractArtifacts: true, extractTarget: extractDir);
                Assert.Equal(8.0, loaded.Metadata.TEnd, 3);
                Assert.True(File.Exists(Path.Combine(outDir!, "generated", "demo_main.py")));
                Assert.True(File.Exists(Path.Combine(outDir!, "generated", "Ctrl_powersim.py")));
                Assert.True(File.Exists(Path.Combine(outDir!, "generated", "run_manifest.json")));
                Assert.True(Directory.GetDirectories(Path.Combine(outDir!, "runs")).Length >= 1);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void ResolvePlotEnvironment_KeepsInteractiveBackend_WhenScriptHasNoLivePlotSession()
        {
            var tmp = NewTempRoot();
            try
            {
                var legacyScript = Path.Combine(tmp, "legacy_demo_main.py");
                File.WriteAllText(legacyScript, "import matplotlib.pyplot as plt\nplt.plot([1,2])\nplt.show()\n");
                var envLegacy = PythonExecutor.ResolvePlotEnvironment(legacyScript, true, false, false);
                Assert.False(envLegacy.UseAgg);
                Assert.False(envLegacy.UseLiveStream);
                Assert.False(envLegacy.SuppressFinalShow);

                var liveScript = Path.Combine(tmp, "live_demo_main.py");
                File.WriteAllText(liveScript, "from python_runtime.live_plot import LivePlotSession\ns = LivePlotSession()\n");
                var envLive = PythonExecutor.ResolvePlotEnvironment(liveScript, true, false, false);
                Assert.True(envLive.UseAgg);
                Assert.True(envLive.UseLiveStream);
                Assert.True(envLive.SuppressFinalShow);

                var envHeadless = PythonExecutor.ResolvePlotEnvironment(legacyScript, true, false, true);
                Assert.True(envHeadless.UseAgg);
                Assert.False(envHeadless.UseLiveStream);

                // Pre-manifest legacy script triggers upgrade (ShouldReuseSavedScript == false)
                var ws = ProjectSimulationWorkspace.ForProjectFile(Path.Combine(tmp, "OldProj.psbproj"), tmp);
                ws.EnsureDirectories();
                File.WriteAllText(ws.MainScriptPath, "import matplotlib.pyplot as plt\nplt.show()\n");
                Assert.True(ws.ShouldReuseSavedScript(null, 5.0, out _, out _) == false);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void ShouldReuseSavedScript_UpgradesLegacyScriptOverStaleManifest_UnlessUserRestored()
        {
            var tmp = NewTempRoot();
            try
            {
                var ws = ProjectSimulationWorkspace.ForProjectFile(Path.Combine(tmp, "OvenLegacy.psbproj"), tmp);
                ws.EnsureDirectories();
                using var dCanvas = new DesignCanvas();
                using var dPalette = new ComponentPalette();
                var canvas = new CanvasManager(dCanvas, dPalette);

                // Create valid manifest matching current canvas
                File.WriteAllText(ws.MainScriptPath, "from python_runtime.live_plot import LivePlotSession\nprint('new')\n");
                ws.UpdateGenerationManifest(canvas, 5.0, ws.MainScriptPath);

                // Simulate old pre-LivePlot demo_main.py extracted on top while stale manifest remained
                File.WriteAllText(ws.MainScriptPath, "import matplotlib.pyplot as plt\nplt.show()\n");
                Assert.False(ws.ShouldReuseSavedScript(canvas, 5.0, out bool canvasChanged, out bool hasLocalEdits));
                Assert.True(canvasChanged);
                Assert.False(hasLocalEdits);

                // When explicitly restored from Run History, RestoreRunSnapshot marks user_restored_legacy
                var snap = ws.ArchiveRunSnapshot("old_run", true, 0, 5.0, ws.MainScriptPath);
                Assert.True(ws.RestoreRunSnapshot(snap));
                Assert.True(ws.ShouldReuseSavedScript(canvas, 5.0, out canvasChanged, out _));
                Assert.False(canvasChanged);
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }
    }
}
