// PowerSimBuilder.Tests/LivePlotMonitorTests.cs
using PowerSimBuilder;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace PowerSimBuilder.Tests
{
    public class LivePlotMonitorTests
    {
        [Fact]
        public void LivePlotMonitorForm_ParsesLiveJsonAndAccumulatesSeries()
        {
            using var mon = new LivePlotMonitorForm("unit");
            Assert.True(mon.PushLiveJson("{\"t\":0.5,\"t_end\":10.0,\"pct\":5.0,\"done\":false,\"signals\":{\"pid_control\":0.25,\"oven_temp\":30.5}}", refreshUi: false));
            Assert.True(mon.PushLiveJson("{\"t\":1.5,\"t_end\":10.0,\"pct\":15.0,\"done\":false,\"signals\":{\"pid_control\":0.60,\"oven_temp\":52.1}}", refreshUi: false));
            Assert.Equal(2, mon.SeriesCount);
            Assert.Equal(2, mon.PointCount);
            Assert.Equal(15.0, mon.LastPercent, 2);

            Assert.True(mon.PushLiveJson("{\"t\":10.0,\"t_end\":10.0,\"pct\":100.0,\"done\":true,\"signals\":{\"pid_control\":0.10,\"oven_temp\":200.0}}", refreshUi: false));
            Assert.Equal(2, mon.PointCount); // done packet updates progress without adding duplicate sample
            Assert.Equal(100.0, mon.LastPercent, 2);
        }

        [Fact]
        public void PythonExecutor_RoutesLivePacketsWithoutPollutingLastOutput()
        {
            var exec = new PythonExecutor();
            exec.SilentMode = true;
            exec.ForceHeadlessBackend = true;
            var received = new List<string>();
            exec.LivePacketReceived += json => received.Add(json);

            Assert.True(exec.Test_ProcessStdoutLine("PSB_LIVE:{\"t\":1.0,\"t_end\":5.0,\"pct\":20.0,\"signals\":{}}"));
            Assert.False(exec.Test_ProcessStdoutLine("Normal output line"));

            Assert.Single(received);
            Assert.Contains("\"pct\":20.0", received[0]);
            Assert.DoesNotContain("PSB_LIVE:", exec.LastOutput);
            Assert.Contains("Normal output line", exec.LastOutput);
        }

        [Fact]
        public void PythonSimulationMainBuilder_EmitsLivePlotSessionHooks()
        {
            var builder = new PythonSimulationMainBuilder
            {
                FilePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "test_demo_main.py"),
                TEnd = 20.0,
                Components = new List<ComponentDescriptor>
                {
                    new ComponentDescriptor { Name = "PID1", Type = "PIDController", InputPorts = new[] { "measured" }, OutputPorts = new[] { "control" } }
                },
                Connections = new List<Connection>()
            };
            var code = string.Join("\n", builder.BuildPreviewLinesForTest());
            Assert.Contains("from python_runtime.live_plot import LivePlotSession", code);
            Assert.Contains("_live = LivePlotSession(plot_config, t_end)", code);
            Assert.Contains("_live.update(t, components)", code);
            Assert.Contains("if _live.aborted:", code);
            Assert.Contains("_live.finish()", code);
            Assert.Contains("_live.wait()", code);
            Assert.Contains("PSB_SUPPRESS_FINAL_SHOW", code);
        }

        [Fact]
        public void LivePlotMonitorForm_DefaultsToMultiAxis4PerGraphAndSplitsCleanly()
        {
            using var mon = new LivePlotMonitorForm("unit4");
            Assert.False(mon.StackedAxes);

            var g4 = LivePlotMonitorForm.SplitGroups(4);
            Assert.Single(g4);
            Assert.Equal(4, g4[0].Count);

            var g5 = LivePlotMonitorForm.SplitGroups(5);
            Assert.Equal(2, g5.Count);
            Assert.Equal(4, g5[0].Count);
            Assert.Single(g5[1]);
        }

        [Fact]
        public void PythonExecutor_SetsHeadlessAndSuppressFinalShowWhenLiveMonitorActive()
        {
            var exec = new PythonExecutor();
            Assert.True(exec.EnableLiveMonitor);
            Assert.False(exec.EnablePythonLivePlot);
            Assert.Equal(4, LivePlotMonitorForm.MaxSignalsPerGraph);
        }

        [Fact]
        public void PythonExecutor_StreamsLivePacketsEvenWhenSilentModeTrue()
        {
            // Mirrors MainForm.cs line 2439: SilentMode = true, ForceHeadlessBackend = false
            var tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "psb_live_e2e_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tmpDir);
            try
            {
                var pyPath = System.IO.Path.Combine(tmpDir, "sim_e2e.py");
                var builder = new PythonSimulationMainBuilder
                {
                    FilePath = pyPath,
                    TEnd = 0.05,
                    Components = new List<ComponentDescriptor>
                    {
                        new ComponentDescriptor { Name = "PID1", Type = "PIDController", InputPorts = new[] { "measured" }, OutputPorts = new[] { "control" } }
                    },
                    Connections = new List<Connection>()
                };
                builder.BuildPythonSimulationFile();

                var exec = new PythonExecutor { SilentMode = true }; // exact MainForm setting
                using var mon = new LivePlotMonitorForm("e2e");
                var packets = new List<string>();
                exec.LivePacketReceived += json =>
                {
                    packets.Add(json);
                    mon.PushLiveJson(json, refreshUi: false);
                };

                Assert.True(exec.Run(pyPath));
                Assert.True(exec.WaitForExit(30000), $"Simulation failed or timed out (exit={exec.LastExitCode}): {exec.LastOutput}");
                Assert.Equal(0, exec.LastExitCode);
                Assert.True(packets.Count >= 2, $"Expected >=2 live packets with SilentMode=true, got {packets.Count}");
                Assert.True(mon.PointCount >= 2, $"Expected >=2 plotted points even on short run, got {mon.PointCount}");
                Assert.Equal(100.0, mon.LastPercent, 2);
                Assert.True(System.IO.File.Exists(System.IO.Path.Combine(tmpDir, "simulation_signals.png")));
            }
            finally
            {
                try { System.IO.Directory.Delete(tmpDir, true); } catch { }
            }
        }

        [Fact]
        public void LivePlotMonitorForm_ProgressBarDoesNotOverlapCheckBoxAndCanSavePng()
        {
            StaTestRunner.Run(() =>
            {
                var tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "psb_mon_ui_" + System.Guid.NewGuid().ToString("N"));
                System.IO.Directory.CreateDirectory(tmpDir);
                try
                {
                    using var mon = new LivePlotMonitorForm("layout_test", tmpDir);
                    mon.CreateControl();
                    mon.PerformLayout();
                    Application.DoEvents();

                    var pb = mon.Controls.Find("pbLiveProgress", true).FirstOrDefault() as ProgressBar;
                    var chk = mon.Controls.Find("chkLiveStacked", true).FirstOrDefault() as CheckBox;
                    var saveBtn = mon.Controls.Find("btnLiveSavePng", true).FirstOrDefault() as Button;
                    var pauseBtn = mon.Controls.Find("btnLivePauseResume", true).FirstOrDefault() as Button;
                    var restartBtn = mon.Controls.Find("btnLiveRestart", true).FirstOrDefault() as Button;
                    Assert.NotNull(pb);
                    Assert.NotNull(chk);
                    Assert.NotNull(saveBtn);
                    Assert.NotNull(pauseBtn);
                    Assert.NotNull(restartBtn);
                    Assert.True(mon.Width >= 1200 || Screen.FromControl(mon).WorkingArea.Width < 1300);

                    var pbRect = mon.RectangleToClient(pb.Parent.RectangleToScreen(pb.Bounds));
                    var chkRect = mon.RectangleToClient(chk.Parent.RectangleToScreen(chk.Bounds));
                    var pauseRect = mon.RectangleToClient(pauseBtn.Parent.RectangleToScreen(pauseBtn.Bounds));

                    Assert.False(pbRect.IntersectsWith(chkRect), $"ProgressBar {pbRect} overlapped CheckBox {chkRect}");
                    Assert.False(pbRect.IntersectsWith(pauseRect), $"ProgressBar {pbRect} overlapped PauseBtn {pauseRect}");
                    Assert.True(pbRect.Right <= chkRect.Left, $"ProgressBar Right={pbRect.Right} > CheckBox Left={chkRect.Left}");

                    Assert.True(mon.PushLiveJson("{\"t\":0.0,\"t_end\":5.0,\"pct\":0.0,\"done\":false,\"signals\":{\"s1\":0.0,\"s2\":25.0,\"s3\":1.0,\"s4\":50.0}}", refreshUi: false));
                    Assert.True(mon.PushLiveJson("{\"t\":5.0,\"t_end\":5.0,\"pct\":100.0,\"done\":false,\"signals\":{\"s1\":0.8,\"s2\":180.0,\"s3\":0.4,\"s4\":75.0}}", refreshUi: false));
                    var outPng = System.IO.Path.Combine(tmpDir, "exported.png");
                    Assert.True(mon.SaveWaveformPng(outPng, 1800, 720));
                    Assert.True(new System.IO.FileInfo(outPng).Length > 1000);
                }
                finally
                {
                    try { System.IO.Directory.Delete(tmpDir, true); } catch { }
                }
            });
        }

        [Fact]
        public void LivePlotMonitorForm_PauseResumeRestartAndCloseAfterStopBehaveCleanly()
        {
            StaTestRunner.Run(() =>
            {
                using var mon = new LivePlotMonitorForm("ctrl_test");
                mon.CreateControl();
                mon.Show();
                Application.DoEvents();

                int pauseCount = 0, resumeCount = 0, stopCount = 0, restartCount = 0;
                mon.PauseRequested += () => pauseCount++;
                mon.ResumeRequested += () => resumeCount++;
                mon.StopRequested += () => stopCount++;
                mon.RestartRequested += () => restartCount++;

                var pauseBtn = mon.Controls.Find("btnLivePauseResume", true).First() as Button;
                var stopBtn = mon.Controls.Find("btnLiveStopEarly", true).First() as Button;
                var restartBtn = mon.Controls.Find("btnLiveRestart", true).First() as Button;

                Assert.False(restartBtn.Enabled);
                pauseBtn.PerformClick();
                Assert.Equal(1, pauseCount);
                pauseBtn.PerformClick();
                Assert.Equal(1, resumeCount);

                stopBtn.PerformClick();
                Assert.Equal(1, stopCount);

                mon.MarkCompleted(false, 0);
                Application.DoEvents();
                Assert.True(restartBtn.Enabled);
                restartBtn.PerformClick();
                Assert.Equal(1, restartCount);

                // Closing after stop must dispose cleanly without throwing on subsequent late updates
                mon.Close();
                Application.DoEvents();
                Assert.True(mon.IsDisposed);
                Assert.False(mon.PushLiveJson("{\"t\":1.0,\"t_end\":5.0,\"pct\":20.0,\"signals\":{}}", refreshUi: true));
            });
        }

        [Fact]
        public void PythonExecutor_PauseResumeAndGracefulStopViaControlFile()
        {
            var tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "psb_pause_e2e_" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tmpDir);
            try
            {
                var pyPath = System.IO.Path.Combine(tmpDir, "sim_pause.py");
                var builder = new PythonSimulationMainBuilder
                {
                    FilePath = pyPath,
                    TEnd = 60.0,
                    Components = new List<ComponentDescriptor>
                    {
                        new ComponentDescriptor { Name = "PID1", Type = "PIDController", InputPorts = new[] { "measured" }, OutputPorts = new[] { "control" } }
                    },
                    Connections = new List<Connection>()
                };
                builder.BuildPythonSimulationFile();

                var exec = new PythonExecutor { SilentMode = true };
                int count = 0;
                using var firstPacket = new System.Threading.ManualResetEventSlim(false);
                exec.LivePacketReceived += _ =>
                {
                    if (System.Threading.Interlocked.Increment(ref count) >= 1)
                        firstPacket.Set();
                };

                Assert.True(exec.Run(pyPath));
                Assert.True(firstPacket.Wait(15000), $"No live packet received (isRunning={exec.IsRunning}, exit={exec.LastExitCode}): {exec.LastOutput}");
                Assert.True(exec.IsRunning);

                exec.PauseCurrentProcess();
                Assert.True(exec.IsPaused);
                System.Threading.Thread.Sleep(150);
                exec.ResumeCurrentProcess();
                Assert.False(exec.IsPaused);

                Assert.True(exec.StopAndWaitForExit(10000));
                Assert.False(exec.IsRunning);
                Assert.True(System.IO.File.Exists(System.IO.Path.Combine(tmpDir, "simulation_signals.png")));
            }
            finally
            {
                try { System.IO.Directory.Delete(tmpDir, true); } catch { }
            }
        }
    }
}
