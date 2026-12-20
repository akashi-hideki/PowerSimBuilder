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
                cmb.SelectedItem = "[SW] MwOven:OV_STOP";

                string gotLayer = null, gotEvent = null;
                mon.LiveEventRequested += (l, e) => { gotLayer = l; gotEvent = e; };
                var btnTrigger = pnl.Controls.OfType<Button>().FirstOrDefault(b => b.Text == "Trigger");
                Assert.NotNull(btnTrigger);
                typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(btnTrigger, new object[] { EventArgs.Empty });

                Assert.Equal("MwOven", gotLayer);
                Assert.Equal("OV_STOP", gotEvent);

                // 4) Verify unified target parsing & value suggestions for HW port, SW global, and SW event
                var hw = EventScheduleEntry.FromUnifiedTarget("OvenMcuUnit.door_pin", 1.0, 10.0, true, true);
                Assert.Equal("input", hw.Kind);
                Assert.Equal("OvenMcuUnit", hw.TargetComponent);
                Assert.Equal("door_pin", hw.PortName);
                Assert.Equal(new[] { "0", "1" }, EventScheduleEntry.SuggestValuesForTarget("OvenMcuUnit.door_pin"));

                var gv = EventScheduleEntry.FromUnifiedTarget("[VAR] stage_mode", 2.0, 20.0, true, true);
                Assert.Equal("global", gv.Kind);
                Assert.Equal("stage_mode", gv.PortName);
                Assert.Equal(2.0, gv.Value);
            });
        }

        [Fact]
        public void LiveEventDispatcher_RealOvenMcuUnit_LiveButtonsWorkImmediatelyWithEmptySchedule()
        {
            string repoRoot = FindRepoRoot();
            string script = @"
import json, tempfile, os, sys
_mcu_dir = 'user_components/OvenMcuUnit' if os.path.isdir('user_components/OvenMcuUnit') else 'PowerSimBuilder.Tests/Fixtures/user_components/OvenMcuUnit'
sys.path.insert(0, _mcu_dir)
from subsystem import OvenMcuUnit
from python_runtime import SimulationData
from python_runtime.live_events import LiveEventDispatcher

mcu = OvenMcuUnit('OvenMcuUnit')
mcu.parameters['generated_path'] = os.path.join(_mcu_dir, 'CookingHeaterController_powersim.py')
mcu.parameters['auto_events'] = 'demo_oven'
mcu.parameters['gate_layer'] = 'DriverInput'
mcu.parameters['gate_states'] = 'InIdle'
mcu.parameters['gate_input_port'] = 'heater_command'
mcu.parameters['gate_output_port'] = 'heater_top_duty'

comps = {'ovenmcuunit': mcu}
sd = SimulationData(0.5)

with tempfile.NamedTemporaryFile('w', suffix='.events', delete=False, encoding='utf-8') as tf:
    qpath = tf.name

try:
    # Empty schedule! Live buttons must work immediately without any scheduled event.
    disp = LiveEventDispatcher(schedule=[], queue_file=qpath)
    duty_before = 0.0
    duty_after_open = -1.0
    duty_after_close = -1.0
    all_events = []

    for step in range(120):
        t = step * 0.5
        if step == 40:  # t = 20.0s: user clicks DOOR_OPEN live button
            with open(qpath, 'a', encoding='utf-8') as f:
                f.write(json.dumps({'kind': 'event', 'target': '', 'layer': 'DriverInput', 'event': 'DOOR_OPEN'}) + '\n')
        if step == 80:  # t = 40.0s: user clicks DOOR_CLOSE live button
            with open(qpath, 'a', encoding='utf-8') as f:
                f.write(json.dumps({'kind': 'event', 'target': '', 'layer': 'DriverInput', 'event': 'DOOR_CLOSE'}) + '\n')

        disp.step(t, comps)
        mcu.inputs['heater_command'] = 1.0
        mcu.inputs['oven_current_temp'] = 50.0
        mcu.inputs['door_pin'] = 0.0
        mcu.update(t, 0.5, sd)
        all_events.extend(mcu.drain_recent_events())

        if step == 30:
            duty_before = float(mcu.outputs['heater_top_duty'])
        elif step == 50:
            duty_after_open = float(mcu.outputs['heater_top_duty'])
        elif step == 90:
            duty_after_close = float(mcu.outputs['heater_top_duty'])

    print(json.dumps({
        'duty_before': duty_before,
        'duty_after_open': duty_after_open,
        'duty_after_close': duty_after_close,
        'labels': [e.get('label', '') for e in all_events],
    }))
finally:
    if os.path.exists(qpath):
        os.remove(qpath)
";
            string tmpPy = Path.Combine(Path.GetTempPath(), $"psb_real_live_{Guid.NewGuid():N}.py");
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
                Assert.Equal(1.0, root.GetProperty("duty_before").GetDouble());
                Assert.Equal(0.0, root.GetProperty("duty_after_open").GetDouble());
                Assert.Equal(1.0, root.GetProperty("duty_after_close").GetDouble());

                var labels = root.GetProperty("labels").EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                Assert.Contains(labels, l => l.Contains("[LIVE] DriverInput:DOOR_OPEN"));
                Assert.Contains(labels, l => l.Contains("InIdle -> InDoorOpen"));
                Assert.Contains(labels, l => l.Contains("[LIVE] DriverInput:DOOR_CLOSE"));
                Assert.Contains(labels, l => l.Contains("InDoorOpen -> InIdle"));
            }
            finally
            {
                if (File.Exists(tmpPy)) File.Delete(tmpPy);
            }
        }

        [Fact]
        public void LiveEventDispatcher_SourceOutputOverride_UpdatesPlottedSignalAndPropagatesDownstream()
        {
            string repoRoot = FindRepoRoot();
            string script = @"
import json, tempfile, os, sys
_mcu_dir = 'user_components/OvenMcuUnit' if os.path.isdir('user_components/OvenMcuUnit') else 'PowerSimBuilder.Tests/Fixtures/user_components/OvenMcuUnit'
sys.path.insert(0, _mcu_dir)
from subsystem import OvenMcuUnit
from python_runtime import SimulationData
from python_runtime.components import StepPulseSource, OvenChamber, PIDController
from python_runtime.live_events import LiveEventDispatcher

door = StepPulseSource('Door Open Switch')
door.parameters['step_time_s'] = 100.0
door.parameters['high_value'] = 1.0
pid = PIDController('PID Controller')
pid.parameters['kp'] = 0.02; pid.parameters['ki'] = 0.001; pid.parameters['out_min'] = 0.0; pid.parameters['out_max'] = 1.0; pid.parameters['setpoint'] = 150.0
oven = OvenChamber('OvenChamber')
oven.parameters['ambient_temp'] = 25.0; oven.parameters['initial_temp'] = 25.0
mcu = OvenMcuUnit('OvenMcuUnit')
mcu.parameters['generated_path'] = os.path.join(_mcu_dir, 'CookingHeaterController_powersim.py')
mcu.parameters['auto_events'] = 'demo_oven'
mcu.parameters['gate_layer'] = 'DriverInput'
mcu.parameters['gate_states'] = 'InIdle'
mcu.parameters['gate_input_port'] = 'heater_command'
mcu.parameters['gate_output_port'] = 'heater_top_duty'

comps = {
    'door open switch': door,
    'pid controller': pid,
    'ovenchamber': oven,
    'ovenmcuunit': mcu,
}
sd = SimulationData(0.5)

with tempfile.NamedTemporaryFile('w', suffix='.events', delete=False, encoding='utf-8') as tf:
    qpath = tf.name

try:
    disp = LiveEventDispatcher(schedule=[], queue_file=qpath)
    door_sig_before = -1.0
    door_sig_after_on = -1.0
    door_sig_after_off = -1.0
    duty_before = -1.0
    duty_after_on = -1.0

    for step in range(120):
        t = step * 0.5
        if step == 40:  # t = 20.0s: override Door Open Switch.value = 1 (before its own t=100s step!)
            with open(qpath, 'a', encoding='utf-8') as f:
                f.write(json.dumps({'kind': 'input', 'target': 'Door Open Switch', 'port': 'value', 'value': 1.0}) + '\n')
        if step == 80:  # t = 40.0s: override Door Open Switch.value = 0
            with open(qpath, 'a', encoding='utf-8') as f:
                f.write(json.dumps({'kind': 'input', 'target': 'Door Open Switch', 'port': 'value', 'value': 0.0}) + '\n')

        disp.step(t, comps)
        for c in comps.values():
            c.update(t, 0.5, sd)
        disp.apply_outputs(comps)

        # Propagate connections (same order as PythonSimulationMainBuilder)
        pid.inputs['measured'] = oven.outputs['oven_current_temp']
        mcu.inputs['heater_command'] = pid.outputs['control']
        mcu.inputs['oven_current_temp'] = oven.outputs['oven_current_temp']
        mcu.inputs['door_pin'] = door.outputs['value']
        oven.inputs['heater_top_duty'] = mcu.outputs['heater_top_duty']

        if step == 30:
            door_sig_before = float(door.outputs['value'])
            duty_before = float(mcu.outputs['heater_top_duty'])
        elif step == 50:
            door_sig_after_on = float(door.outputs['value'])
            duty_after_on = float(mcu.outputs['heater_top_duty'])
        elif step == 90:
            door_sig_after_off = float(door.outputs['value'])

    print(json.dumps({
        'door_sig_before': door_sig_before,
        'door_sig_after_on': door_sig_after_on,
        'door_sig_after_off': door_sig_after_off,
        'duty_before': duty_before,
        'duty_after_on': duty_after_on,
    }))
finally:
    if os.path.exists(qpath):
        os.remove(qpath)
";
            string tmpPy = Path.Combine(Path.GetTempPath(), $"psb_src_ovr_{Guid.NewGuid():N}.py");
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
                Assert.Equal(0.0, root.GetProperty("door_sig_before").GetDouble());
                Assert.Equal(1.0, root.GetProperty("door_sig_after_on").GetDouble());
                Assert.Equal(0.0, root.GetProperty("door_sig_after_off").GetDouble());
                Assert.True(root.GetProperty("duty_before").GetDouble() > 0.0);
                Assert.Equal(0.0, root.GetProperty("duty_after_on").GetDouble());
            }
            finally
            {
                if (File.Exists(tmpPy)) File.Delete(tmpPy);
            }
        }

        [Fact]
        public void LiveEventDispatcher_SwGlobalOverride_And_Long300sStressCycle()
        {
            string repoRoot = FindRepoRoot();
            string script = @"
import json, tempfile, os, sys
_mcu_dir = 'user_components/OvenMcuUnit' if os.path.isdir('user_components/OvenMcuUnit') else 'PowerSimBuilder.Tests/Fixtures/user_components/OvenMcuUnit'
sys.path.insert(0, _mcu_dir)
from subsystem import OvenMcuUnit
from python_runtime import SimulationData
from python_runtime.live_events import LiveEventDispatcher

mcu = OvenMcuUnit('OvenMcuUnit')
mcu.parameters['generated_path'] = os.path.join(_mcu_dir, 'CookingHeaterController_powersim.py')
mcu.parameters['auto_events'] = 'demo_oven'
mcu.parameters['gate_layer'] = 'DriverInput'
mcu.parameters['gate_states'] = 'InIdle'
mcu.parameters['gate_input_port'] = 'heater_command'
mcu.parameters['gate_output_port'] = 'heater_top_duty'

comps = {'ovenmcuunit': mcu}
sd = SimulationData(0.5)

with tempfile.NamedTemporaryFile('w', suffix='.events', delete=False, encoding='utf-8') as tf:
    qpath = tf.name

try:
    sched = [
        {'time': 25.0, 'kind': 'global', 'port': 'stage_mode', 'value': 3.0, 'enabled': True},
        {'time': 50.0, 'kind': 'event', 'layer': 'DriverInput', 'event': 'DOOR_OPEN', 'enabled': True},
        {'time': 100.0, 'kind': 'event', 'layer': 'DriverInput', 'event': 'DOOR_CLOSE', 'enabled': True},
    ]
    disp = LiveEventDispatcher(schedule=sched, queue_file=qpath)
    duties = {}

    for step in range(600):
        t = step * 0.5
        if step == 300:  # t = 150.0s live DOOR_OPEN
            with open(qpath, 'a', encoding='utf-8') as f:
                f.write(json.dumps({'kind': 'event', 'layer': 'DriverInput', 'event': 'DOOR_OPEN'}) + '\n')
        if step == 400:  # t = 200.0s live DOOR_CLOSE
            with open(qpath, 'a', encoding='utf-8') as f:
                f.write(json.dumps({'kind': 'event', 'layer': 'DriverInput', 'event': 'DOOR_CLOSE'}) + '\n')

        disp.step(t, comps)
        mcu.inputs['heater_command'] = 1.0
        mcu.inputs['oven_current_temp'] = 60.0
        mcu.update(t, 0.5, sd)
        disp.apply_outputs(comps)

        if step in (40, 120, 220, 320, 420):
            duties[str(step)] = float(mcu.outputs['heater_top_duty'])

    rt = mcu._comp._runtime
    stage_mode = float(rt.globals.get('stage_mode', -1.0)) if rt and hasattr(rt, 'globals') else -1.0
    print(json.dumps({'stage_mode': stage_mode, 'duties': duties}))
finally:
    if os.path.exists(qpath):
        os.remove(qpath)
";
            string tmpPy = Path.Combine(Path.GetTempPath(), $"psb_stress_{Guid.NewGuid():N}.py");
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
                Assert.Equal(3.0, root.GetProperty("stage_mode").GetDouble());
                var duties = root.GetProperty("duties");
                Assert.Equal(1.0, duties.GetProperty("40").GetDouble());   // t=20s heating
                Assert.Equal(0.0, duties.GetProperty("120").GetDouble());  // t=60s after sched DOOR_OPEN
                Assert.Equal(1.0, duties.GetProperty("220").GetDouble());  // t=110s after sched DOOR_CLOSE
                Assert.Equal(0.0, duties.GetProperty("320").GetDouble());  // t=160s after live DOOR_OPEN
                Assert.Equal(1.0, duties.GetProperty("420").GetDouble());  // t=210s after live DOOR_CLOSE
            }
            finally
            {
                if (File.Exists(tmpPy)) File.Delete(tmpPy);
            }
        }

        [Fact]
        public void EventScheduleForm_LoadDoorSwitchSample_PrefersSourceValueOverDownstreamPin()
        {
            var candidates = new[]
            {
                "Door Open Switch.value",
                "OvenMcuUnit.door_pin",
                "OvenMcuUnit.heater_command",
            };
            using var dlg = new EventScheduleForm(new System.Collections.Generic.List<EventScheduleEntry>(), candidates, 300.0);
            dlg.Show();
            try
            {
                Button sampleBtn = null;
                foreach (Control c in dlg.Controls)
                {
                    if (c is FlowLayoutPanel flp)
                    {
                        foreach (Control child in flp.Controls)
                        {
                            if (child is Button b && b.Text.IndexOf("Sample", StringComparison.OrdinalIgnoreCase) >= 0)
                                sampleBtn = b;
                        }
                    }
                }
                Assert.NotNull(sampleBtn);
                sampleBtn.PerformClick();
                var okBtn = dlg.AcceptButton as Button;
                Assert.NotNull(okBtn);
                okBtn.PerformClick();
                Assert.Equal(2, dlg.ResultEntries.Count);
                Assert.Equal("Door Open Switch", dlg.ResultEntries[0].TargetComponent);
                Assert.Equal("value", dlg.ResultEntries[0].PortName);
                Assert.Equal(1.0, dlg.ResultEntries[0].Value);
                Assert.Equal("Door Open Switch", dlg.ResultEntries[1].TargetComponent);
                Assert.Equal("value", dlg.ResultEntries[1].PortName);
                Assert.Equal(0.0, dlg.ResultEntries[1].Value);
            }
            finally
            {
                dlg.Close();
            }
        }

        [Fact]
        public void LiveEventDispatcher_PollQueueFile_HandlesUtf8BomAndPartialLinesWithoutDrops()
        {
            string repoRoot = FindRepoRoot();
            string script = @"
import json, os, tempfile
from python_runtime.live_events import LiveEventDispatcher

with tempfile.NamedTemporaryFile('wb', suffix='.events', delete=False) as tf:
    qpath = tf.name

try:
    disp = LiveEventDispatcher(schedule=[], queue_file=qpath)
    # 1. Write first line WITH UTF-8 BOM (as C# Encoding.UTF8 used to do)
    with open(qpath, 'wb') as f:
        f.write(b'\xef\xbb\xbf' + json.dumps({'kind': 'input', 'target': 'Door Open Switch', 'port': 'value', 'value': 0.0}).encode('utf-8') + b'\n')
    c1 = disp._poll_queue_file()
    assert len(c1) == 1 and c1[0]['value'] == 0.0, f'BOM line dropped: {c1}'

    # 2. Write a partial line without newline -> must NOT advance past it
    part = json.dumps({'kind': 'input', 'target': 'Door Open Switch', 'port': 'value', 'value': 1.0}).encode('utf-8')
    with open(qpath, 'ab') as f:
        f.write(part[:20])
    assert disp._poll_queue_file() == []

    # 3. Finish the partial line + append 4 rapid lines -> all 5 received with 0 drops
    with open(qpath, 'ab') as f:
        f.write(part[20:] + b'\n')
        for v in (0.0, 1.0, 0.0, 1.0):
            f.write(json.dumps({'kind': 'input', 'target': 'Door Open Switch', 'port': 'value', 'value': v}).encode('utf-8') + b'\n')
    c2 = disp._poll_queue_file()
    assert [x['value'] for x in c2] == [1.0, 0.0, 1.0, 0.0, 1.0], f'Rapid lines dropped: {c2}'
    print('OK')
finally:
    os.unlink(qpath)
";
            string tmpPy = Path.Combine(Path.GetTempPath(), $"psb_bom_test_{Guid.NewGuid():N}.py");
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
                Assert.True(proc.WaitForExit(15000));
                Assert.True(proc.ExitCode == 0, $"stderr:\n{stderr}");
                Assert.Equal("OK", stdout.Trim());
            }
            finally
            {
                if (File.Exists(tmpPy)) File.Delete(tmpPy);
            }
        }

        [Fact]
        public void StaTableProjectReader_ReadsOptionalPowerSimEventSchedule_AndLegacyXmlWithoutSchedule()
        {
            var reader = new StaTableProjectReader();

            // 1. Legacy XML without <PowerSimEventSchedule>
            string legacyXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Project name=""LegacyProj"">
  <Tab name=""DriverInput"">
    <StateMachine layer_name=""DriverInput"">
      <States><State name=""InIdle"" initial=""true"" /></States>
      <Events><Event name=""DOOR_OPEN"" id=""1"" delivery_type=""direct"" /></Events>
      <Transitions />
    </StateMachine>
  </Tab>
</Project>";
            var resLegacy = reader.Parse(legacyXml);
            Assert.Empty(resLegacy.Errors);
            Assert.NotNull(resLegacy.Project);
            Assert.Empty(resLegacy.Project.PowerSimEventSchedule);

            // 2. StaTable XML with <PowerSimEventSchedule>
            string schedXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Project name=""OvenProj"">
  <Tab name=""DriverInput"">
    <StateMachine layer_name=""DriverInput"">
      <States><State name=""InIdle"" initial=""true"" /><State name=""InDoorOpen"" /></States>
      <Events><Event name=""DOOR_OPEN"" id=""1"" delivery_type=""direct"" /></Events>
      <Transitions />
    </StateMachine>
  </Tab>
  <PowerSimEventSchedule>
    <Entry time=""25.5"" kind=""event"" target="""" layer=""DriverInput"" event=""DOOR_OPEN"" port="""" value=""1.0"" enabled=""true"" live_button=""true"" />
    <Entry time=""0.0"" kind=""global"" target="""" layer="""" event="""" port=""stage_mode"" value=""2.0"" enabled=""false"" live_button=""true"" />
    <Entry time=""60.0"" kind=""input"" target=""Door Open Switch"" layer="""" event="""" port=""value"" value=""0.0"" enabled=""true"" live_button=""false"" />
  </PowerSimEventSchedule>
</Project>";
            var resSched = reader.Parse(schedXml);
            Assert.Empty(resSched.Errors);
            Assert.NotNull(resSched.Project);
            Assert.Equal(3, resSched.Project.PowerSimEventSchedule.Count);

            var e0 = resSched.Project.PowerSimEventSchedule[0];
            Assert.Equal(25.5, e0.TimeSeconds, 3);
            Assert.Equal("event", e0.Kind);
            Assert.Equal("DriverInput", e0.Layer);
            Assert.Equal("DOOR_OPEN", e0.EventName);
            Assert.True(e0.Enabled);
            Assert.True(e0.LiveButton);

            var e1 = resSched.Project.PowerSimEventSchedule[1];
            Assert.Equal("global", e1.Kind);
            Assert.Equal("stage_mode", e1.PortName);
            Assert.Equal(2.0, e1.Value, 3);
            Assert.False(e1.Enabled);

            var e2 = resSched.Project.PowerSimEventSchedule[2];
            Assert.Equal("input", e2.Kind);
            Assert.Equal("Door Open Switch", e2.TargetComponent);
            Assert.Equal("value", e2.PortName);
            Assert.Equal(0.0, e2.Value, 3);
            Assert.False(e2.LiveButton);
        }
    }
}
