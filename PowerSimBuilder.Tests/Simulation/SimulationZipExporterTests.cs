using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using PowerSimBuilder;
using Xunit;

namespace PowerSimBuilder.Tests.Simulation
{
    public class SimulationZipExporterTests
    {
        private static string FindRepoSrc()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var src = Path.Combine(dir.FullName, "src");
                if (Directory.Exists(Path.Combine(src, "python_runtime")))
                    return src;
                dir = dir.Parent;
            }
            return "";
        }

        [Fact]
        public void Export_CreatesPortableExecutableZip_WithLocalizedPathsAndRuntime()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_zip_exp_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                var projFile = Path.Combine(tmp, "OvenPortable.psbproj");
                var ws = ProjectSimulationWorkspace.ForProjectFile(projFile, tmp);
                ws.EnsureDirectories();

                var ctrlFile = Path.Combine(ws.GeneratedDir, "CustomCtrl_powersim.py");
                File.WriteAllText(ctrlFile,
                    "class Runtime:\n" +
                    "    def step(self):\n" +
                    "        return 42\n" +
                    "def build_runtime():\n" +
                    "    return Runtime()\n");

                // Script has an absolute stale Windows path on C:\old_pc\... that Export must rewrite portably
                var mainCode =
                    "from __future__ import annotations\n" +
                    "import os\n" +
                    "from python_runtime import SimulationData\n" +
                    "components = {'ctrl': type('C', (), {'parameters': {}})()}\n" +
                    "components[\"ctrl\"].parameters[\"generated_path\"] = \"C:\\\\stale_path\\\\CustomCtrl_powersim.py\"\n" +
                    "p = components[\"ctrl\"].parameters[\"generated_path\"]\n" +
                    "assert os.path.isfile(p), f'Missing {p}'\n" +
                    "sd = SimulationData(time_step=0.01)\n" +
                    "print('PORTABLE_OK', len(sd.logs), os.path.basename(p))\n";
                File.WriteAllText(ws.MainScriptPath, mainCode);
                File.WriteAllBytes(ws.LatestPlotPath, new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
                ws.UpdateGenerationManifest(null, 5.0, ws.MainScriptPath);

                var srcDir = FindRepoSrc();
                var zipPath = Path.Combine(tmp, "portable_sim.zip");
                var res = SimulationZipExporter.Export(zipPath, ws, null, new SimulationZipOptions
                {
                    IncludePythonRuntime = !string.IsNullOrEmpty(srcDir),
                    IncludePlots = true,
                    IncludeRunHistory = false,
                    IncludeProjectArchive = false,
                    SourceRootOverride = srcDir,
                });

                Assert.True(File.Exists(zipPath));
                Assert.True(res.FileCount >= 5);

                var unzipDir = Path.Combine(tmp, "unzipped");
                ZipFile.ExtractToDirectory(zipPath, unzipDir);

                var bundleRoot = Path.Combine(unzipDir, "OvenPortable_simulation");
                var extractedMain = Path.Combine(bundleRoot, "generated", "demo_main.py");
                Assert.True(File.Exists(extractedMain));
                Assert.True(File.Exists(Path.Combine(bundleRoot, "generated", "CustomCtrl_powersim.py")));
                Assert.True(File.Exists(Path.Combine(bundleRoot, "generated", "simulation_signals.png")));
                Assert.True(File.Exists(Path.Combine(bundleRoot, "run_simulation.bat")));
                Assert.True(File.Exists(Path.Combine(bundleRoot, "README_SIMULATION.txt")));

                if (!string.IsNullOrEmpty(srcDir))
                {
                    Assert.True(res.RuntimeIncluded);
                    // Execute completely standalone with empty PYTHONPATH
                    var psi = new ProcessStartInfo("python", $"\"{extractedMain}\"")
                    {
                        WorkingDirectory = Path.Combine(bundleRoot, "generated"),
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    psi.EnvironmentVariables["PYTHONPATH"] = "";
                    using var proc = Process.Start(psi);
                    Assert.NotNull(proc);
                    var stdout = proc!.StandardOutput.ReadToEnd();
                    var stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(10000);
                    Assert.True(proc.ExitCode == 0, $"Standalone ZIP Python execution failed:\nSTDOUT:{stdout}\nSTDERR:{stderr}");
                    Assert.Contains("PORTABLE_OK 0 CustomCtrl_powersim.py", stdout);
                }
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        [Fact]
        public void PythonEditorForm_ShowsExportZipButton_OnlyWhenRunEnabled()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "psb_ed_zip_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".py");
            File.WriteAllText(tmp, "print('hi')\n");
            try
            {
                using (var edSim = new PythonEditorForm(tmp, enableRunButtons: true))
                {
                    var btn = edSim.Controls.Find("btnExportZip", true);
                    Assert.Single(btn);
                    Assert.True(edSim.Test_BtnExportZipVisible);
                }
                using (var edComp = new PythonEditorForm(tmp, enableRunButtons: false))
                {
                    var btn = edComp.Controls.Find("btnExportZip", true);
                    Assert.Single(btn);
                    Assert.False(edComp.Test_BtnExportZipVisible);
                }
            }
            finally { try { File.Delete(tmp); } catch { } }
        }
    }
}
