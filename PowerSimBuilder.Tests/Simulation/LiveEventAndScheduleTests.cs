using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using PowerSimBuilder;
using PowerSimBuilder.Tests.Gui;
using Xunit;

namespace PowerSimBuilder.Tests.Simulation
{
    public class LiveEventAndScheduleTests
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
            throw new DirectoryNotFoundException("Could not locate PowerSimBuilder.sln");
        }

        [Fact]
        public void LiveEventDispatcher_ScheduledAndLiveQueue_FireAtExactTimes()
        {
            string repoRoot = FindRepoRoot();
            string script = @"
import json, tempfile, os
from python_runtime.live_events import LiveEventDispatcher

class FakeRuntime:
    def __init__(self):
        self.dispatched = []
    def dispatch_event(self, layer, event):
        self.dispatched.append((layer, event))

class FakeComp:
    def __init__(self):
        self._runtime = FakeRuntime()
        self.inputs = {'door_pin': 0.0}

comp = FakeComp()
comps = {'ovenmcuunit': comp}

with tempfile.NamedTemporaryFile('w', suffix='.events', delete=False, encoding='utf-8') as tf:
    qpath = tf.name

try:
    sched = [
        {'time': 0.05, 'kind': 'event', 'target': '', 'layer': 'DriverInput', 'event': 'DOOR_OPEN', 'enabled': True},
        {'time': 0.08, 'kind': 'input', 'target': 'OvenMcuUnit', 'port': 'door_pin', 'value': 1.0, 'enabled': True},
    ]
    disp = LiveEventDispatcher(schedule=sched, queue_file=qpath)
    for step in range(10):
        t = step * 0.01
        if step == 6:
            with open(qpath, 'a', encoding='utf-8') as f:
                f.write(json.dumps({'kind': 'event', 'target': '', 'layer': 'MwOven', 'event': 'OV_STOP'}) + '\n')
        disp.step(t, comps)

    evs = disp.drain_recent_events()
    print(json.dumps({
        'dispatched': comp._runtime.dispatched,
        'door_pin': comp.inputs['door_pin'],
        'event_count': len(evs),
        'labels': [e['label'] for e in evs],
    }))
finally:
    if os.path.exists(qpath):
        os.remove(qpath)
";
            string tmpPy = Path.Combine(Path.GetTempPath(), $"psb_live_ev_{Guid.NewGuid():N}.py");
            File.WriteAllText(tmpPy, script, new UTF8Encoding(false));
            try
            {
                var psi = new ProcessStartInfo("python", $"\"{tmpPy}\"")
                {
                    WorkingDirectory = repoRoot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.Environment["PYTHONPATH"] = Path.Combine(repoRoot, "src");
                using var proc = Process.Start(psi);
                Assert.NotNull(proc);
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                Assert.True(proc.WaitForExit(30000));
                Assert.True(proc.ExitCode == 0, $"stderr:\n{stderr}");

                using var doc = JsonDocument.Parse(stdout.Trim());
                var root = doc.RootElement;
                Assert.Equal(2, root.GetProperty("dispatched").GetArrayLength());
                Assert.Equal(1.0, root.GetProperty("door_pin").GetDouble());
                Assert.Equal(3, root.GetProperty("event_count").GetInt32());
            }
            finally
            {
                if (File.Exists(tmpPy)) File.Delete(tmpPy);
            }
        }

        [Fact]
        public void LivePlotMonitorForm_QuickEventButton_FiresLiveEventRequested()
        {
            GuiSta.Run(() =>
            {
                using var mon = new LivePlotMonitorForm("test.py");
                string gotLayer = null;
                string gotEvent = null;
                mon.LiveEventRequested += (l, e) => { gotLayer = l; gotEvent = e; };

                var pnl = mon.Controls.Find("pnlLiveEventControls", searchAllChildren: true).FirstOrDefault();
                Assert.NotNull(pnl);
                var btnDoor = pnl.Controls.Cast<Control>()
                    .SelectMany(c => new[] { c }.Concat(c.Controls.Cast<Control>()))
                    .OfType<Button>()
                    .FirstOrDefault(b => b.Text == "DOOR_OPEN");
                Assert.NotNull(btnDoor);
                var onClick = typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                onClick.Invoke(btnDoor, new object[] { EventArgs.Empty });

                Assert.Equal("DriverInput", gotLayer);
                Assert.Equal("DOOR_OPEN", gotEvent);
            });
        }

        [Fact]
        public void EventScheduleForm_InitializesWithEntries()
        {
            GuiSta.Run(() =>
            {
                var entries = new List<EventScheduleEntry>
                {
                    new EventScheduleEntry { TimeSeconds = 50.0, Kind = "event", Layer = "DriverInput", EventName = "DOOR_OPEN", Enabled = true },
                    new EventScheduleEntry { TimeSeconds = 120.0, Kind = "event", Layer = "DriverInput", EventName = "DOOR_CLOSE", Enabled = true },
                };
                using var dlg = new EventScheduleForm(entries, new[] { "OvenMcuUnit" });
                Assert.Equal(2, dlg.ResultEntries.Count);
            });
        }

        [Fact]
        public void LivePlotMonitorForm_ZeroLiveButtons_InitialIrqLogVisible_And_ComboBoxTrigger()
        {
            GuiSta.Run(() =>
            {
                using var mon = new LivePlotMonitorForm("test.py");
                mon.Show();

                // 1) IRQ Log listbox must be visible immediately on startup
                var lst = mon.Controls.Find("lstLiveIrqEvents", searchAllChildren: true).FirstOrDefault();
                Assert.NotNull(lst);
                Assert.True(lst.Visible, "IRQ Log panel should be visible from startup.");

                // 2) When user unchecks LiveBtn on all entries, quick button host must have EXACTLY 0 buttons
                mon.SetLiveEventButtons(new[]
                {
                    new EventScheduleEntry { TimeSeconds = 120.0, Kind = "event", Layer = "DriverInput", EventName = "DOOR_OPEN", Enabled = true, LiveButton = false },
                });
                var pnl = mon.Controls.Find("pnlLiveEventControls", searchAllChildren: true).FirstOrDefault();
                Assert.NotNull(pnl);
                var host = pnl.Controls.OfType<FlowLayoutPanel>().FirstOrDefault();
                Assert.NotNull(host);
                Assert.Empty(host.Controls.OfType<Button>());

                // 3) ComboBox trigger selector must be populated and fire LiveEventRequested
                var cmb = mon.Controls.Find("cmbCustomLiveEvent", searchAllChildren: true).OfType<ComboBox>().FirstOrDefault();
                Assert.NotNull(cmb);
                Assert.True(cmb.Items.Count >= 3);
                cmb.SelectedItem = "MwOven:OV_STOP";

                string gotLayer = null, gotEvent = null;
                mon.LiveEventRequested += (l, e) => { gotLayer = l; gotEvent = e; };
                var btnTrigger = pnl.Controls.OfType<Button>().FirstOrDefault(b => b.Text == "Trigger");
                Assert.NotNull(btnTrigger);
                typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(btnTrigger, new object[] { EventArgs.Empty });

                Assert.Equal("MwOven", gotLayer);
                Assert.Equal("OV_STOP", gotEvent);
            });
        }
    }
}
