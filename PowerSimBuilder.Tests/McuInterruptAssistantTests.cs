// PowerSimBuilder.Tests/McuInterruptAssistantTests.cs
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PowerSimBuilder.ComponentEdit;
using Xunit;

namespace PowerSimBuilder.Tests
{
    public class McuInterruptAssistantTests
    {
        private static string FindRepoRoot()
        {
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "PowerSimBuilder.sln")))
                    return dir;
                dir = Path.GetDirectoryName(dir) ?? "";
            }
            return Directory.GetCurrentDirectory();
        }

        [Fact]
        public void BuiltInMcuDescriptors_ExistInDictionary_AndMergeIntoLegacyPaletteXml()
        {
            string[] expectedNames =
            {
                "MCU ADC",
                "MTU TimeBase",
                "MTU CompareMatch",
                "MTU InputCapture",
                "MCU ExtIRQ",
                "MCU SysTick",
            };

            foreach (var name in expectedNames)
            {
                Assert.True(ComponentDescriptorDictionary.Descriptors.ContainsKey(name), $"Missing descriptor '{name}'");
                var desc = ComponentDescriptorDictionary.Descriptors[name];
                Assert.Equal("MCU / Interrupt", desc.Category);
            }

            Assert.Contains(
                ComponentDescriptorDictionary.Descriptors["Controller Box"].Parameters,
                p => p.Name == "irq_bindings");

            // Simulate an older cached XML list missing the new MCU blocks and irq_bindings
            var legacyList = new System.Collections.Generic.List<ComponentDescriptor>
            {
                new ComponentDescriptor
                {
                    Name = "Controller Box",
                    Type = "ControllerBox",
                    Category = "Control",
                    Parameters = new System.Collections.Generic.List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "generated_path", Type = "string", DefaultValue = "" },
                    },
                    InputPorts = new[] { "door_open" },
                    OutputPorts = new[] { "error_code" },
                }
            };

            bool changed = ComponentPaletteStorage.MergeMissingBuiltInDescriptors(legacyList);
            Assert.True(changed);
            foreach (var name in expectedNames)
                Assert.Contains(legacyList, d => d.Name == name);
            Assert.Contains(
                legacyList.First(d => d.Type == "ControllerBox").Parameters,
                p => p.Name == "irq_bindings");
        }

        [Fact]
        public void GuiAssembler_PlacesAndWiresMtuBlocks_BindsControllerIrq_AndGeneratesRunnablePython()
        {
            var repoRoot = FindRepoRoot();
            var pyOut = Path.Combine(Path.GetTempPath(), "psb_mcu_sim_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".py");

            try
            {
                string generatedCode = "";
                StaTestRunner.Run(() =>
                {
                    using var dc = new DesignCanvas();
                    using var dp = new ComponentPalette();
                    var mgr = new CanvasManager(dc, dp);

                    var cbDesc = ComponentDescriptorDictionary.Descriptors["Controller Box"];
                    mgr.AddComponent(cbDesc, new Point(560, 80));
                    var cb = mgr.GetAllComponents()[0];

                var spec = new McuInterruptAssistantForm.McuPresetSpec
                {
                    PresetKey = "mtu_compare_match",
                    PclkHz = 72_000_000.0,
                    Prescaler = 72,
                    CountMode = "up",
                    TopTicks = 1000,
                    TgrTicks = 250,
                    OutputAction = "pwm_active_high",
                    BindToControllerBox = true,
                    IrqPortName = "irq_mtu_match",
                    IrqLayer = "MwOven",
                    IrqEvent = "EV_MTU_MATCH",
                    IrqMode = "queue",
                };

                var (gdClk, gdPre) = McuInterruptAssistantForm.GetArmClockPreset(2);
                Assert.Equal(120_000_000.0, gdClk);
                Assert.Equal(120, gdPre);
                var (atClk, atPre) = McuInterruptAssistantForm.GetArmClockPreset(4);
                Assert.Equal(240_000_000.0, atClk);
                Assert.Equal(240, atPre);

                var builtInPacks = McuVendorPackLoader.LoadAllPacks(repoRoot);
                var builtInProfiles = McuVendorPackLoader.GetAllProfiles(builtInPacks);
                Assert.DoesNotContain(builtInProfiles, p => p.DisplayName.Contains("RX MTU", StringComparison.OrdinalIgnoreCase));

                    var res = McuInterruptAssistantForm.BuildAndPlacePreset(mgr, spec, cb);
                    Assert.Equal(2, res.PlacedComponents.Count);
                    Assert.True(res.BoundControllerIrq);
                    Assert.Equal(2, res.ConnectionsAdded);
                    Assert.Contains("irq_mtu_match", cb.Descriptor.InputPorts);
                    Assert.Equal("irq_mtu_match->MwOven:EV_MTU_MATCH:queue", cb.Parameters["irq_bindings"]?.ToString());

                    var builder = new PythonSimulationMainBuilder
                    {
                        FilePath = pyOut,
                        TEnd = 0.02,
                        Components = mgr.UsedComponentDescriptors,
                        ComponentInstances = mgr.GetAllComponents(),
                        Connections = mgr.Connections,
                    };
                    builder.BuildPythonSimulationFile();
                });

                Assert.True(File.Exists(pyOut));
                generatedCode = File.ReadAllText(pyOut);

                Assert.Contains("from python_runtime.components import ControllerBox, MtuCompareMatch, MtuTimeBase", generatedCode);
                Assert.Contains("irq_bindings", generatedCode);
                Assert.Contains("irq_mtu_match->MwOven:EV_MTU_MATCH:queue", generatedCode);

                File.WriteAllText(pyOut, generatedCode);
                var psi = new ProcessStartInfo("python", $"-m py_compile \"{pyOut}\"")
                {
                    WorkingDirectory = repoRoot,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using var proc = Process.Start(psi);
                string err = proc!.StandardError.ReadToEnd();
                proc.WaitForExit(15000);
                Assert.True(proc.ExitCode == 0, $"py_compile failed: {err}");
            }
            finally
            {
                try { if (File.Exists(pyOut)) File.Delete(pyOut); } catch { }
            }
        }

        [Fact]
        public void CustomPythonScaffold_And_AiPromptMcuMode_WorkTogether()
        {
            var tmpProj = Path.Combine(Path.GetTempPath(), "psb_custom_mcu_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpProj);
            try
            {
                string pyPath = McuInterruptAssistantForm.ScaffoldCustomMcuSubsystem(
                    tmpProj,
                    "CustomPhaseShiftPwm",
                    templateIdx: 1,
                    inputsCsv: "vin, enable, reset",
                    outputsCsv: "pwm_a, irq_cycle",
                    paramsCsv: "top_ticks=800, tgr_ticks=400");

                Assert.True(File.Exists(pyPath));
                string src = File.ReadAllText(pyPath);
                Assert.Contains("class CustomPhaseShiftPwm(Component):", src);

                var descs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(tmpProj, "");
                var desc = descs.FirstOrDefault(d => d.Name == "CustomPhaseShiftPwm");
                Assert.NotNull(desc);
                Assert.Contains("vin", desc!.InputPorts);
                Assert.Contains("pwm_a", desc.OutputPorts);
                Assert.Contains(desc.Parameters, p => p.Name == "top_ticks");

                var prompt = AiPromptAssistantForm.BuildPromptOffline(
                    src,
                    mode: "mcu_interrupt",
                    goal: "Add dead-time phase shift output",
                    slim: false);
                Assert.Equal("mcu_interrupt", prompt.ModeUsed);
                Assert.Contains("CustomPhaseShiftPwm", prompt.PromptText);
                Assert.Contains("MtuTimeBase", prompt.PromptText);

                StaTestRunner.Run(() =>
                {
                    using var aiDlg = new AiPromptAssistantForm(
                        () => src,
                        () => 1,
                        pyPath,
                        5.0,
                        "",
                        "",
                        "",
                        initialMode: "mcu_interrupt",
                        initialGoal: "Add dead-time phase shift");
                    Assert.Equal("Add dead-time phase shift", aiDlg.CurrentGoalText);
                });
            }
            finally
            {
                try { Directory.Delete(tmpProj, recursive: true); } catch { }
            }
        }

        [Fact]
        public void VendorPackSystem_SupportsExternalRaRzPackZipImport_AndReloadInForm()
        {
            var tmpRoot = Path.Combine(Path.GetTempPath(), "psb_vendor_pack_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var projDir = Path.Combine(tmpRoot, "project");
            var vendorsDir = Path.Combine(tmpRoot, "shared_vendors");
            var ucDir = Path.Combine(projDir, "user_components");
            var zipPath = Path.Combine(tmpRoot, "renesas_ra_rz_vendor_pack.zip");
            Directory.CreateDirectory(projDir);
            Directory.CreateDirectory(vendorsDir);

            var prevEnv = Environment.GetEnvironmentVariable("PSB_MCU_VENDORS_DIR");
            try
            {
                Environment.SetEnvironmentVariable("PSB_MCU_VENDORS_DIR", vendorsDir);

                // Template produces valid RA/RZ vendor pack JSON
                string templateJson = McuVendorPackLoader.BuildTemplatePackJson("renesas_ra_rz", "Renesas RA / RZ");
                var parsedTemplate = McuVendorPackLoader.TryParsePackJson(templateJson);
                Assert.NotNull(parsedTemplate);
                Assert.Contains(parsedTemplate!.Profiles, p => p.Id == "ra6m5_gpt_100mhz");
                Assert.Contains(parsedTemplate.Profiles, p => p.Id == "rzt2m_mtu3_gpt_200mhz");

                // Manufacturer distributes a .zip containing pack JSON + custom peripheral Python block
                string stagedPyPath = McuInterruptAssistantForm.ScaffoldCustomMcuSubsystem(
                    Path.Combine(tmpRoot, "stage"),
                    "RenesasGptPwm",
                    0,
                    "enable",
                    "gtioca, ovf_irq",
                    "top_ticks=1000");
                string stagedPy = File.ReadAllText(stagedPyPath);

                using (var fs = File.Create(zipPath))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var jsonEntry = archive.CreateEntry("renesas_ra_rz.json");
                    using (var sw = new StreamWriter(jsonEntry.Open(), new UTF8Encoding(false)))
                        sw.Write(templateJson);

                    var pyEntry = archive.CreateEntry("user_components/RenesasGptPwm/subsystem.py");
                    using (var sw = new StreamWriter(pyEntry.Open(), new UTF8Encoding(false)))
                        sw.Write(stagedPy);
                }

                var importRes = McuVendorPackLoader.ImportVendorPack(zipPath, vendorsDir, ucDir, overwrite: true);
                Assert.True(importRes.Ok, importRes.ErrorMessage);
                Assert.Equal(1, importRes.PacksInstalled);
                Assert.Equal(1, importRes.CustomComponentsInstalled);
                Assert.Contains("renesas_ra_rz", importRes.InstalledPackIds);
                Assert.Contains("RenesasGptPwm", importRes.InstalledComponentNames);

                var customDescs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(projDir, "");
                Assert.Contains(customDescs, d => d.Name == "RenesasGptPwm");

                StaTestRunner.Run(() =>
                {
                    using var dc = new DesignCanvas();
                    using var dp = new ComponentPalette();
                    var mgr = new CanvasManager(dc, dp);
                    using var form = new McuInterruptAssistantForm(mgr, projDir);
                    form.ReloadVendorProfiles("rzt2m_mtu3_gpt_200mhz");
                    var selected = form.GetSelectedVendorProfile();
                    Assert.NotNull(selected);
                    Assert.Equal("rzt2m_mtu3_gpt_200mhz", selected!.Id);
                    Assert.Equal(200_000_000.0, selected.ClockHz);
                });
            }
            finally
            {
                Environment.SetEnvironmentVariable("PSB_MCU_VENDORS_DIR", prevEnv);
                try { Directory.Delete(tmpRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void MainForm_TwoRowToolbars_PaletteSubsystemButton_And_StaTableMcuPlacement()
        {
            StaTestRunner.Run(() =>
            {
                using var main = new MainForm();
                main.Show();
                main.Hide();
                main.PerformLayout();

                // Systematic MenuStrip bar at topmost (File / Edit / Controller / Subsystems / Simulation / Language)
                Assert.NotNull(main.MainMenuStrip);
                var menuStrip = main.MainMenuStrip!;
                Assert.Equal("menuStripMain", menuStrip.Name);
                Assert.Contains(menuStrip.Items.Cast<System.Windows.Forms.ToolStripItem>(), m => m.Name == "menuFile");
                Assert.Contains(menuStrip.Items.Cast<System.Windows.Forms.ToolStripItem>(), m => m.Name == "menuEdit");
                Assert.Contains(menuStrip.Items.Cast<System.Windows.Forms.ToolStripItem>(), m => m.Name == "menuMcuSubsystem");
                Assert.Contains(menuStrip.Items.Cast<System.Windows.Forms.ToolStripItem>(), m => m.Name == "menuSubsystems");
                Assert.Contains(menuStrip.Items.Cast<System.Windows.Forms.ToolStripItem>(), m => m.Name == "menuSimulation");
                Assert.Contains(menuStrip.Items.Cast<System.Windows.Forms.ToolStripItem>(), m => m.Name == "menuLanguage");

                // Single streamlined Quick Toolbar directly below MenuStrip
                var quickBar = main.Controls.OfType<System.Windows.Forms.ToolStrip>().FirstOrDefault(s => !(s is System.Windows.Forms.MenuStrip));
                Assert.NotNull(quickBar);
                Assert.Equal("toolStrip1", quickBar!.Name);
                Assert.True(menuStrip.Top <= quickBar.Top, $"Expected MenuStrip above Quick Toolbar, got {menuStrip.Top} vs {quickBar.Top}");

                // MCU button must NOT be on MainForm toolbar
                Assert.DoesNotContain(quickBar.Items.Cast<System.Windows.Forms.ToolStripItem>(), i => i.Name == "mcuInterruptButton");

                // Subsystem Library button moved from top toolbar into Left Palette pane
                Assert.DoesNotContain(quickBar.Items.Cast<System.Windows.Forms.ToolStripItem>(), i => i.Name == "subsystemLibraryButton");
                var paletteLibBtn = main.Controls.Find("subsystemLibraryButton", searchAllChildren: false).FirstOrDefault();
                Assert.NotNull(paletteLibBtn);

                // Left Palette 2-Tab split (Standard/Plant vs MCU Peripherals + Wizard) & non-overlapping bottom reserve
                var palHost = main.Controls.Find("paletteHostPanel", searchAllChildren: false).FirstOrDefault();
                var palReserve = main.Controls.Find("pnlPaletteBottomReserve", searchAllChildren: true).FirstOrDefault();
                var tabMode = main.Controls.Find("tabPaletteMode", searchAllChildren: true).FirstOrDefault() as System.Windows.Forms.TabControl;
                var btnPalWiz = main.Controls.Find("btnPaletteMcuWizard", searchAllChildren: true).FirstOrDefault();
                var cmbCat = main.Controls.Find("cmbPaletteCategory", searchAllChildren: true).FirstOrDefault() as System.Windows.Forms.ComboBox;
                var pal = main.Controls.Find("componentPalette1", searchAllChildren: true).FirstOrDefault() as ComponentPalette
                    ?? palHost?.Controls.OfType<ComponentPalette>().FirstOrDefault();
                Assert.NotNull(palHost);
                Assert.NotNull(palReserve);
                Assert.NotNull(tabMode);
                Assert.Equal(2, tabMode!.TabCount);
                Assert.NotNull(btnPalWiz);
                Assert.NotNull(cmbCat);
                Assert.NotNull(pal);
                Assert.True(palReserve!.Height >= 75);

                // Tab 0 (Standard / Plant): excludes MCU Peripherals
                tabMode.SelectedIndex = 0;
                Assert.DoesNotContain(pal!.Controls.OfType<System.Windows.Forms.Button>(), b => b.Text == "Advanced Timer 4Ch");

                // Tab 1 (MCU Peripherals): shows ONLY MCU Peripherals including Advanced Timer 4Ch & Complementary PWM 3Ch
                tabMode.SelectedIndex = 1;
                Assert.Contains(pal.Controls.OfType<System.Windows.Forms.Button>(), b => b.Text == "Advanced Timer 4Ch");
                Assert.Contains(pal.Controls.OfType<System.Windows.Forms.Button>(), b => b.Text == "Complementary PWM 3Ch");
                Assert.DoesNotContain(pal.Controls.OfType<System.Windows.Forms.Button>(), b => b.Text == "OvenChamber");
                tabMode.SelectedIndex = 0;

                // Wizard navigation in McuInterruptAssistantForm (3 peripheral-unit steps)
                using var wiz = new McuInterruptAssistantForm(null, Directory.GetCurrentDirectory());
                Assert.Equal(1, wiz.CurrentStep);
                wiz.GoToStep(1);
                Assert.Equal(2, wiz.CurrentStep);
                wiz.GoToStep(2);
                Assert.Equal(3, wiz.CurrentStep);

                // StaTableImportForm exposes MCU / TIM setup button
                using var staImport = new StaTableImportForm();
                var staMcuBtn = staImport.Controls.Find("btnMcuSetup", searchAllChildren: true).FirstOrDefault();
                Assert.NotNull(staMcuBtn);

                // PythonEditorForm exposes MCU / TIM button only for ControllerBox / StaTable role scripts
                using var plainEditor = new PythonEditorForm(null, false, "def f():\n    return 1\n");
                plainEditor.Test_UpdateRegisterSnippetAvailability();
                Assert.False(plainEditor.Test_BtnMcuAssistantVisible);

                using var cbEditor = new PythonEditorForm(null, false, "# STABLE_USER_CODE_START:MwOven.F_Test\nreturn 0\n# STABLE_USER_CODE_END:MwOven.F_Test\n");
                cbEditor.ComponentType = "ControllerBox";
                cbEditor.Test_UpdateRegisterSnippetAvailability();
                Assert.True(cbEditor.Test_BtnMcuAssistantVisible);
            });
        }

        [Fact]
        public void Phase2_TimTrgoAdc_And_SysTick_And_StaTableImportAutoPlacement()
        {
            var repoRoot = FindRepoRoot();
            var pyOut = Path.Combine(Path.GetTempPath(), "psb_mcu_p2_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".py");
            try
            {
                string generated = "";
                StaTestRunner.Run(() =>
                {
                    using var dc = new DesignCanvas();
                    using var dp = new ComponentPalette();
                    var mgr = new CanvasManager(dc, dp);

                    var cbDesc = ComponentDescriptorDictionary.Descriptors["Controller Box"];
                    var spec = new McuInterruptAssistantForm.McuPresetSpec
                    {
                        PresetKey = "tim_trgo_adc",
                        PclkHz = 120_000_000.0,
                        Prescaler = 120,
                        CountMode = "up",
                        TopTicks = 1000,
                        Rcr = 1,
                        TrgoSource = "update",
                        AdcTriggerMode = "ext_trigger",
                        BindToControllerBox = true,
                        IrqPortName = "irq_adc_eoc",
                        IrqLayer = "MwOven",
                        IrqEvent = "EV_ADC_SYNC_EOC",
                        IrqMode = "queue",
                    };

                    var res = MainForm.ApplyPendingMcuPresetOnImport(mgr, cbDesc, spec);
                    Assert.NotNull(res);
                    Assert.Equal(2, res!.PlacedComponents.Count); // TimeBase + ADC
                    Assert.True(res.BoundControllerIrq);
                    Assert.Contains(mgr.Connections, c => c.StartPort == "trgo" && c.EndPort == "trig_in");
                    Assert.Contains(mgr.Connections, c => c.StartPort == "eoc_irq" && c.EndPort == "irq_adc_eoc");

                    // Also test SysTick placement
                    var stSpec = new McuInterruptAssistantForm.McuPresetSpec
                    {
                        PresetKey = "systick_timer",
                        PclkHz = 72_000_000.0,
                        SysTickPeriodMs = 1.0,
                        BindToControllerBox = false,
                    };
                    var stRes = McuInterruptAssistantForm.BuildAndPlacePreset(mgr, stSpec);
                    Assert.Single(stRes.PlacedComponents);
                    Assert.Equal("McuSysTick", stRes.PlacedComponents[0].Descriptor.Type);

                    var builder = new PythonSimulationMainBuilder
                    {
                        FilePath = pyOut,
                        TEnd = 0.01,
                        Components = mgr.UsedComponentDescriptors,
                        ComponentInstances = mgr.GetAllComponents(),
                        Connections = mgr.Connections,
                    };
                    builder.BuildPythonSimulationFile();
                });

                Assert.True(File.Exists(pyOut));
                generated = File.ReadAllText(pyOut);
                Assert.Contains("McuSysTick", generated);
                Assert.Contains("MtuTimeBase", generated);
                Assert.Contains("McuAdc", generated);
                Assert.Contains("\"rcr\"] = 1", generated);
                Assert.Contains("\"trigger_mode\"] = \"ext_trigger\"", generated);

                var psi = new ProcessStartInfo("python", $"-m py_compile \"{pyOut}\"")
                {
                    WorkingDirectory = repoRoot,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using var proc = Process.Start(psi);
                string err = proc!.StandardError.ReadToEnd();
                proc.WaitForExit(15000);
                Assert.True(proc.ExitCode == 0, $"py_compile failed: {err}");
            }
            finally
            {
                try { if (File.Exists(pyOut)) File.Delete(pyOut); } catch { }
            }
        }

        [Fact]
        public void SoftwareEvalPeripherals_DescriptorsAndWizardWiring_ExposeNewPortsAndParams()
        {
            var adc = ComponentDescriptorDictionary.Descriptors["MCU ADC"];
            Assert.Contains("eoc_clear", adc.InputPorts);
            Assert.Contains("overrun_flag", adc.OutputPorts);
            Assert.Contains("busy", adc.OutputPorts);

            var cm = ComponentDescriptorDictionary.Descriptors["MTU CompareMatch"];
            Assert.Contains("update_in", cm.InputPorts);
            Assert.Contains("active_tgr", cm.OutputPorts);
            Assert.Contains(cm.Parameters, p => p.Name == "preload_enable");

            var ic = ComponentDescriptorDictionary.Descriptors["MTU InputCapture"];
            Assert.Contains("overflow_in", ic.InputPorts);
            Assert.Contains("overcapture_flag", ic.OutputPorts);
            Assert.Contains("timeout_flag", ic.OutputPorts);
            Assert.Contains(ic.Parameters, p => p.Name == "timeout_ms");

            var ext = ComponentDescriptorDictionary.Descriptors["MCU ExtIRQ"];
            Assert.Contains("irq_enable", ext.InputPorts);
            Assert.Contains("pending_flag", ext.OutputPorts);
            Assert.Contains(ext.Parameters, p => p.Name == "debounce_ms");

            StaTestRunner.Run(() =>
            {
                using var dc = new DesignCanvas();
                using var dp = new ComponentPalette();
                var mgr = new CanvasManager(dc, dp);

                var pwmSpec = new McuInterruptAssistantForm.McuPresetSpec
                {
                    PresetKey = "mtu_compare_match",
                    PreloadEnable = true,
                    DeadTimeTicks = 20,
                    BindToControllerBox = false,
                };
                var pwmRes = McuInterruptAssistantForm.BuildAndPlacePreset(mgr, pwmSpec);
                Assert.Contains(mgr.Connections, c => c.StartPort == "uev_irq" && c.EndPort == "update_in");
                var placedCm = Assert.Single(pwmRes.PlacedComponents, c => c.Descriptor.Type == "MtuCompareMatch");
                Assert.Equal(true, placedCm.Parameters["preload_enable"]);
                Assert.Equal(20, Convert.ToInt32(placedCm.Parameters["dead_time_ticks"]));

                var icSpec = new McuInterruptAssistantForm.McuPresetSpec
                {
                    PresetKey = "mtu_input_capture",
                    CaptureTimeoutMs = 15.0,
                    BindToControllerBox = false,
                };
                var icRes = McuInterruptAssistantForm.BuildAndPlacePreset(mgr, icSpec);
                Assert.Contains(mgr.Connections, c => c.StartPort == "overflow_irq" && c.EndPort == "overflow_in");
                var placedIc = Assert.Single(icRes.PlacedComponents, c => c.Descriptor.Type == "MtuInputCapture");
                Assert.Equal(15.0, Convert.ToDouble(placedIc.Parameters["timeout_ms"]));

                var advSpec = new McuInterruptAssistantForm.McuPresetSpec
                {
                    PresetKey = "adv_timer_4ch",
                    PreloadEnable = true,
                    BindToControllerBox = false,
                };
                var advRes = McuInterruptAssistantForm.BuildAndPlacePreset(mgr, advSpec);
                Assert.Contains(advRes.PlacedComponents, c => c.Descriptor.Type == "AdvancedTimer4Ch");

                var compSpec = new McuInterruptAssistantForm.McuPresetSpec
                {
                    PresetKey = "comp_pwm_3ch",
                    DeadTimeTicks = 100,
                    BindToControllerBox = false,
                };
                var compRes = McuInterruptAssistantForm.BuildAndPlacePreset(mgr, compSpec);
                Assert.Contains(compRes.PlacedComponents, c => c.Descriptor.Type == "ComplementaryPwm3Ch");
                Assert.Contains(mgr.Connections, c => c.StartPort == "trgo_adc" && c.EndPort == "trig_in");

                var extSpec = new McuInterruptAssistantForm.McuPresetSpec
                {
                    PresetKey = "ext_irq_simple",
                    ExtIrqThreshold = 1.0,
                    BindToControllerBox = false,
                };
                var extRes = McuInterruptAssistantForm.BuildAndPlacePreset(mgr, extSpec);
                var placedExt = Assert.Single(extRes.PlacedComponents, c => c.Descriptor.Type == "McuExtIrq");
                Assert.Equal(1.0, Convert.ToDouble(placedExt.Parameters["threshold"]));
            });
        }

        [Fact]
        public void StaTableIrqCatalog_ParsesLayersEventsAndDeliveryMode()
        {
            const string samplePy = @"
class DriverInputController(StaTableControllerBase):
    LAYER_NAME = ""DriverInput""
    TRANSITIONS = [
        (""InIdle"", ""SENSOR_TICK"", None, None, ""InSensing""),
        (""InSensing"", ""EXTRA_EV"", None, None, ""InIdle""),
    ]
    EVENTS = {
        ""SENSOR_TICK"": {""id"": 1, ""delivery"": ""queue"", ""priority"": 0},
        ""ADC_DONE"": {""id"": 2, ""delivery"": ""direct"", ""priority"": 0},
    }
class MwOvenController(StaTableControllerBase):
    LAYER_NAME = ""MwOven""
    EVENTS = {
        ""START_OVEN"": {""id"": 10, ""delivery"": ""queue""},
    }
";
            var schema = StaTableIrqCatalog.ParsePythonSource(samplePy, "sample.py");
            Assert.True(schema.Layers.ContainsKey("DriverInput"));
            Assert.True(schema.Layers.ContainsKey("MwOven"));
            var diEvents = schema.Layers["DriverInput"];
            Assert.Contains(diEvents, e => e.Name == "SENSOR_TICK" && e.Delivery == "queue");
            Assert.Contains(diEvents, e => e.Name == "ADC_DONE" && e.Delivery == "direct");
            Assert.Contains(diEvents, e => e.Name == "EXTRA_EV");

            var (irqPorts, irqBindings) = ControllerBoxDescriptorBuilder.ExtractDirectIrqPortsAndBindings(samplePy);
            Assert.Contains("irq_ADC_DONE", irqPorts);
            Assert.DoesNotContain("irq_SENSOR_TICK", irqPorts);
            Assert.Contains("irq_ADC_DONE->DriverInput:ADC_DONE:direct", irqBindings);
        }

        [Fact]
        public void StaTableIrqConnectorForm_ConnectsExistingPeripheralAndPopulatesWizardDropdowns()
        {
            StaTestRunner.Run(() =>
            {
                using var dc = new DesignCanvas();
                using var dp = new ComponentPalette();
                var mgr = new CanvasManager(dc, dp);

                // Place ControllerBox + MCU ADC on canvas
                mgr.AddComponent(ComponentDescriptorDictionary.Descriptors["Controller Box"], new System.Drawing.Point(320, 80));
                var cb = mgr.GetAllComponents().Last();
                mgr.AddComponent(ComponentDescriptorDictionary.Descriptors["MCU ADC"], new System.Drawing.Point(80, 80));
                var adc = mgr.GetAllComponents().Last();

                var candidates = StaTableIrqCatalog.FindIrqSourceCandidates(mgr, cb);
                Assert.Contains(candidates, c => ReferenceEquals(c.Component, adc) && c.PortName == "eoc_irq");

                // 1) Connector dialog connects existing MCU ADC.eoc_irq -> ControllerBox.irq_eoc
                using (var connector = new StaTableIrqConnectorForm(mgr, cb))
                {
                    connector.Show();
                    var cmbSrc = Assert.IsType<System.Windows.Forms.ComboBox>(connector.Controls.Find("cmbConnectIrqSource", true).First());
                    var txtPort = Assert.IsType<System.Windows.Forms.TextBox>(connector.Controls.Find("txtConnectIrqPort", true).First());
                    var cmbLayer = Assert.IsType<System.Windows.Forms.ComboBox>(connector.Controls.Find("cmbConnectIrqLayer", true).First());
                    var cmbEvent = Assert.IsType<System.Windows.Forms.ComboBox>(connector.Controls.Find("cmbConnectIrqEvent", true).First());
                    var btnConnect = Assert.IsType<System.Windows.Forms.Button>(connector.Controls.Find("btnConnectIrqBind", true).First());

                    Assert.True(cmbSrc.Items.Count > 0);
                    Assert.Equal("irq_eoc", txtPort.Text);
                    cmbLayer.Text = "DriverInput";
                    cmbEvent.Text = "ADC_DONE";
                    btnConnect.PerformClick();

                    Assert.Contains("irq_eoc->DriverInput:ADC_DONE:", cb.Parameters["irq_bindings"]?.ToString() ?? "");
                    Assert.Contains(mgr.Connections, c => c.StartPort == "eoc_irq" && c.EndPort == "irq_eoc");
                }

                // 2) Connector dialog supports pre-selecting source component & port (for Canvas IRQ drag-connect)
                using (var connector2 = new StaTableIrqConnectorForm(mgr, cb, initialSourceComponent: adc, initialSourcePort: "eoc_irq"))
                {
                    var cmbSrc2 = Assert.IsType<System.Windows.Forms.ComboBox>(connector2.Controls.Find("cmbConnectIrqSource", true).First());
                    Assert.Contains("eoc_irq", cmbSrc2.SelectedItem?.ToString() ?? "");
                }

                // 3) DesignCanvas context menu includes MenuConnectIrqIsr
                Assert.NotNull(dc.ContextMenuStrip);
                Assert.True(dc.ContextMenuStrip.Items.ContainsKey("MenuConnectIrqIsr"));
            });
        }

        [Fact]
        public void MainForm_CreateNewMcuSubsystemTab_AutoSwitchesPaletteToMcuAndBack()
        {
            StaTestRunner.Run(() =>
            {
                using var form = new MainForm();
                form.Show();
                form.Hide();

                var paletteTab = Assert.IsType<System.Windows.Forms.TabControl>(form.Controls.Find("tabPaletteMode", true).First());
                var canvasTabs = Assert.IsType<System.Windows.Forms.TabControl>(form.Controls.Find("canvasTabControl", true).First());
                Assert.Equal(0, paletteTab.SelectedIndex);
                Assert.Single(canvasTabs.TabPages);

                // Create MCU Subsystem Tab -> auto-switches palette to Tab 1 (MCU Peripherals)
                form.CreateNewMcuSubsystemTab("OvenMcuUnit");
                Assert.Equal(2, canvasTabs.TabPages.Count);
                Assert.Equal(1, paletteTab.SelectedIndex);
                Assert.Single(form.Controls.Find("btnBannerAddTestHarness", true));
                Assert.Single(form.Controls.Find("btnBannerImportStaTable", true));
                Assert.Single(form.Controls.Find("btnBannerRegisterMcuSubsystem", true));

                // Switch back to Main Project tab -> auto-switches palette back to Tab 0 (Standard / Plant)
                canvasTabs.SelectedIndex = 0;
                Assert.Equal(0, paletteTab.SelectedIndex);
            });
        }

        [Fact]
        public void LivePlotMonitor_ParsesIrqAndStateTransitionEvents()
        {
            const string json = @"{""t"":100.0,""t_end"":300.0,""pct"":33.3,""done"":false,""aborted"":false,""signals"":{""temp"":190.5},""events"":[{""t"":100.0,""kind"":""irq"",""label"":""irq_ext -> MwOven:OV_STOP""},{""t"":100.0,""kind"":""state"",""label"":""MwOven: PidHeating -> OvIdle""}]}";
            var pkt = LivePlotMonitorForm.ParsePacket(json);
            Assert.NotNull(pkt);
            Assert.Equal(2, pkt.Events.Count);
            Assert.Equal("irq", pkt.Events[0].Kind);
            Assert.Contains("OV_STOP", pkt.Events[0].Label);
            Assert.Equal("state", pkt.Events[1].Kind);
            Assert.Contains("OvIdle", pkt.Events[1].Label);

            StaTestRunner.Run(() =>
            {
                using var mon = new LivePlotMonitorForm("test");
                mon.Show();
                mon.Hide();
                mon.PushLiveJson(@"{""t"":10.0,""t_end"":100.0,""pct"":10.0,""done"":false,""aborted"":false,""signals"":{""temp"":80.5}}", refreshUi: false);
                mon.PushLiveJson(@"{""t"":50.0,""t_end"":100.0,""pct"":50.0,""done"":false,""aborted"":false,""signals"":{""temp"":185.0}}", refreshUi: false);
                var readout = mon.FormatCrosshairReadout(48.0);
                Assert.Contains("t=50.000s", readout);
                Assert.Contains("temp=185", readout);
                Assert.Single(mon.Controls.Find("chkLiveEventLog", true));
            });
        }

        [Fact]
        public void PaletteSearch_And_ControllerIrqTooltip_Work()
        {
            Assert.Equal(
                "IRQ -> ISR: MwOven:OV_STOP:direct",
                ComponentControl.FormatIrqBindingTooltipForPort(
                    "irq_eoc->DriverInput:ADC_DONE:direct, irq_ext->MwOven:OV_STOP:direct",
                    "irq_ext"));
            Assert.Equal(
                "",
                ComponentControl.FormatIrqBindingTooltipForPort(
                    "irq_eoc->DriverInput:ADC_DONE:direct",
                    "oven_current_temp"));

            StaTestRunner.Run(() =>
            {
                using var form = new MainForm();
                form.Show();
                form.Hide();
                var search = Assert.IsType<System.Windows.Forms.TextBox>(form.Controls.Find("txtPaletteSearch", true).First());
                search.Text = "Step";
                var host = form.Controls.Find("paletteHostPanel", true).First();
                var palette = host.Controls.OfType<ComponentPalette>().First();
                var visibleButtons = palette.Controls.OfType<System.Windows.Forms.Button>().Select(b => b.Text).ToList();
                Assert.Contains(visibleButtons, t => t.IndexOf("Step", StringComparison.OrdinalIgnoreCase) >= 0);
                Assert.DoesNotContain(visibleButtons, t => t.IndexOf("OvenChamber", StringComparison.OrdinalIgnoreCase) >= 0);

                // Verify per-MCU palette selector switches visible peripherals
                var paletteTab = Assert.IsType<System.Windows.Forms.TabControl>(form.Controls.Find("tabPaletteMode", true).First());
                paletteTab.SelectedIndex = 1;
                var cmbMcu = Assert.IsType<System.Windows.Forms.ComboBox>(form.Controls.Find("cmbPaletteMcuProfile", true).First());
                Assert.True(cmbMcu.Items.Count >= 4);
                // Select "Simple Timer / ADC / INT" -> excludes Advanced Timer 4Ch
                int simpleIdx = cmbMcu.Items.IndexOf("Simple Timer / ADC / INT");
                Assert.True(simpleIdx >= 0);
                cmbMcu.SelectedIndex = simpleIdx;
                var simpleBtns = palette.Controls.OfType<System.Windows.Forms.Button>().Select(b => b.Text).ToList();
                Assert.Contains(simpleBtns, t => t.IndexOf("MCU ADC", StringComparison.OrdinalIgnoreCase) >= 0);
                Assert.DoesNotContain(simpleBtns, t => t.IndexOf("Advanced Timer 4Ch", StringComparison.OrdinalIgnoreCase) >= 0);
            });
        }

        [Fact]
        public void SubsystemBoundaryBadges_ExactCountAndNoOrphanBadges_AfterPortShrink()
        {
            StaTestRunner.Run(() =>
            {
                using var form = new MainForm();
                form.Show();
                form.Hide();

                var largeDesc = new ComponentDescriptor
                {
                    Name = "TestMcuCtrl",
                    Type = "ControllerBox",
                    Category = "Control",
                    InputPorts = new[] { "in1", "in2", "in3", "in4", "in5", "in6", "in7", "in8", "irq_A", "irq_B" },
                    OutputPorts = new[] { "out1", "out2", "out3", "out4", "out5", "out6" },
                    Parameters = new System.Collections.Generic.List<ParameterDescriptor>(),
                };
                form.CreateNewMcuSubsystemTab("QuantBadgeTest", largeDesc);

                var canvasTabs = form.Controls.Find("canvasTabControl", true).OfType<System.Windows.Forms.TabControl>().First();
                var subPage = canvasTabs.SelectedTab;
                var subCanvas = subPage.Controls.OfType<DesignCanvas>().First();
                var cb = subCanvas.Controls.OfType<ComponentControl>().First(c => c.Descriptor.Type == "ControllerBox");
                int initialHeight = cb.Height;

                // Shrink ports (simulating Select Ports... deselecting most ports)
                var smallDesc = new ComponentDescriptor
                {
                    Name = "TestMcuCtrl",
                    Type = "ControllerBox",
                    Category = "Control",
                    InputPorts = new[] { "in1", "in2", "irq_A" },
                    OutputPorts = new[] { "out1", "out2" },
                    Parameters = new System.Collections.Generic.List<ParameterDescriptor>(),
                };
                cb.ApplyUpdatedDescriptor(smallDesc);
                // Trigger PortsChanged via internal helper / OnTabCanvasModified
                var portsChangedField = typeof(DesignCanvas).GetField("PortsChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var del = portsChangedField?.GetValue(subCanvas) as EventHandler;
                del?.Invoke(subCanvas, EventArgs.Empty);

                // Quantitative invariants:
                // 1) Component height must shrink
                Assert.True(cb.Height < initialHeight, $"Expected height < {initialHeight}, got {cb.Height}");

                // 2) Exact IN/OUT badge counts match current unconnected ports (0 orphan badges)
                var badges = subCanvas.BoundaryPortBadges;
                var inBadges = badges.Where(b => b.IsInput).ToList();
                var outBadges = badges.Where(b => !b.IsInput).ToList();
                Assert.Equal(3, inBadges.Count);
                Assert.Equal(2, outBadges.Count);

                // 3) Every badge port name exists in current Descriptor
                foreach (var b in inBadges)
                    Assert.Contains(b.Port, cb.Descriptor.InputPorts);
                foreach (var b in outBadges)
                    Assert.Contains(b.Port, cb.Descriptor.OutputPorts);
            });
        }

        [Fact]
        public void PortSelector_And_Builder_EnforceIrqIsInputOnly()
        {
            StaTestRunner.Run(() =>
            {
                var candidates = new[] { "oven_current_temp", "heater_top_duty", "irq_ADC_DONE", "irq_OV_STOP", "irq_ext" };
                using var ctrl = new PortSelectorControl();
                ctrl.SetCandidates(candidates);
                ctrl.SetSelection(
                    new[] { "oven_current_temp", "irq_ADC_DONE" },
                    new[] { "heater_top_duty", "irq_ADC_DONE", "irq_OV_STOP" });

                // Quantitative invariant: irq_* must NEVER appear in Output candidates or SelectedOutputs
                var outSelected = ctrl.GetSelectedOutputs();
                Assert.Contains("heater_top_duty", outSelected);
                Assert.DoesNotContain(outSelected, s => s.StartsWith("irq_", StringComparison.OrdinalIgnoreCase));

                var inSelected = ctrl.GetSelectedInputs();
                Assert.Contains("irq_ADC_DONE", inSelected);
            });

            // Also verify ControllerBoxDescriptorBuilder strips any irq_* passed into selectedOutputs
            string tmpPy = Path.Combine(Path.GetTempPath(), $"psb_irq_out_test_{Guid.NewGuid():N}.py");
            try
            {
                File.WriteAllText(tmpPy, "GLOBAL_VARIABLES = {'oven_current_temp': 0, 'heater_top_duty': 0}\n");
                var desc = ControllerBoxDescriptorBuilder.Build(
                    "IrqGuardTest",
                    tmpPy,
                    selectedInputs: new[] { "oven_current_temp", "irq_OV_STOP" },
                    selectedOutputs: new[] { "heater_top_duty", "irq_OV_STOP", "irq_ADC_DONE" },
                    includeDirectIrqPorts: true);
                Assert.Contains("irq_OV_STOP", desc.InputPorts);
                Assert.Contains("heater_top_duty", desc.OutputPorts);
                Assert.DoesNotContain(desc.OutputPorts, p => p.StartsWith("irq_", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                if (File.Exists(tmpPy)) File.Delete(tmpPy);
            }
        }

        [Fact]
        public void ControllerBox_PortPitch_EveryPortUniquelyHitTestable_WithoutOverlap()
        {
            StaTestRunner.Run(() =>
            {
                var manyInputs = Enumerable.Range(1, 14).Select(i => i <= 10 ? $"in_{i}" : $"irq_EV_{i}").ToArray();
                var desc = new ComponentDescriptor
                {
                    Name = "ManyPortCtrl",
                    Type = "ControllerBox",
                    Category = "Control",
                    InputPorts = manyInputs,
                    OutputPorts = new[] { "out_1", "out_2", "out_3" },
                    Parameters = new System.Collections.Generic.List<ParameterDescriptor>(),
                };
                using var cc = new ComponentControl(desc);
                // Every single input port center must uniquely hit-test to itself
                for (int i = 0; i < manyInputs.Length; i++)
                {
                    float ratio = (i + 1f) / (manyInputs.Length + 1);
                    int yPos = (int)(cc.Height * ratio);
                    var center = new System.Drawing.Point(ComponentControl.PortRadius, yPos);
                    Assert.True(cc.TryFindPortAt(center, out var hitName, out var isInput), $"Port {manyInputs[i]} not hit at y={yPos}");
                    Assert.True(isInput);
                    Assert.Equal(manyInputs[i], hitName);
                }
                // Center of component body must NOT hit any port
                Assert.False(cc.TryFindPortAt(new System.Drawing.Point(cc.Width / 2, cc.Height / 2), out _, out _));
            });
        }
    }
}
