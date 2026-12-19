using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PowerSimBuilder;
using PowerSimBuilder.Tests.Gui;
using Xunit;

namespace PowerSimBuilder.Tests.Simulation
{
    public class PreSimulationValidatorTests
    {
        [Fact]
        public void CleanWiredCircuit_ProducesZeroWarnings()
        {
            GuiSta.Run(() =>
            {
                using var canvas = new DesignCanvas();
                var srcDesc = new ComponentDescriptor
                {
                    Name = "StepSrc",
                    Type = "StepPulseSource",
                    Category = "Sources",
                    InputPorts = Array.Empty<string>(),
                    OutputPorts = new[] { "value" },
                    Parameters = new List<ParameterDescriptor>(),
                };
                var gainDesc = new ComponentDescriptor
                {
                    Name = "Gain1",
                    Type = "Gain",
                    Category = "Math",
                    InputPorts = new[] { "input" },
                    OutputPorts = new[] { "output" },
                    Parameters = new List<ParameterDescriptor>(),
                };

                canvas.AddComponent(srcDesc, new Point(40, 40));
                canvas.AddComponent(gainDesc, new Point(260, 40));
                var src = canvas.Components[0];
                var gain = canvas.Components[1];
                var conns = new List<Connection>
                {
                    new Connection { StartComponent = src, StartPort = "value", EndComponent = gain, EndPort = "input" },
                };
                var plots = new List<PlotSignalConfig>
                {
                    new PlotSignalConfig { Component = "Gain1", Port = "output", Section = "outputs", Enabled = true },
                };

                var warnings = PreSimulationValidator.Validate(canvas.Components, conns, plots);
                Assert.Empty(warnings);
            });
        }

        [Fact]
        public void UnconnectedPlotSignals_And_MissingPorts_DetectedQuantitatively()
        {
            GuiSta.Run(() =>
            {
                using var canvas = new DesignCanvas();
                var gainDesc = new ComponentDescriptor
                {
                    Name = "IsolatedGain",
                    Type = "Gain",
                    Category = "Math",
                    InputPorts = new[] { "input" },
                    OutputPorts = new[] { "output" },
                    Parameters = new List<ParameterDescriptor>(),
                };
                canvas.AddComponent(gainDesc, new Point(40, 40));

                var plots = new List<PlotSignalConfig>
                {
                    new PlotSignalConfig { Component = "IsolatedGain", Port = "output", Section = "outputs", Enabled = true },
                    new PlotSignalConfig { Component = "IsolatedGain", Port = "input", Section = "inputs", Enabled = true },
                    new PlotSignalConfig { Component = "IsolatedGain", Port = "removed_port", Section = "outputs", Enabled = true },
                    new PlotSignalConfig { Component = "GhostBlock", Port = "out", Section = "outputs", Enabled = true },
                };

                var warnings = PreSimulationValidator.Validate(canvas.Components, Array.Empty<Connection>(), plots);

                Assert.Equal(4, warnings.Count);
                Assert.Equal(2, warnings.Count(w => w.Code == PreSimWarningCode.PlotUnconnected));
                Assert.Single(warnings, w => w.Code == PreSimWarningCode.PlotMissingPort);
                Assert.Single(warnings, w => w.Code == PreSimWarningCode.PlotMissingComponent);
            });
        }

        [Fact]
        public void UnconnectedIrq_MissingStaTable_And_IsolatedBlock_DetectedQuantitatively()
        {
            GuiSta.Run(() =>
            {
                using var canvas = new DesignCanvas();
                var ctrlDesc = new ComponentDescriptor
                {
                    Name = "Ctrl1",
                    Type = "ControllerBox",
                    Category = "Control",
                    InputPorts = new[] { "temp", "irq_DOOR_OPEN", "irq_ADC_DONE" },
                    OutputPorts = new[] { "heater_duty" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "generated_path", Type = "string", DefaultValue = "" },
                    },
                };
                var orphanDesc = new ComponentDescriptor
                {
                    Name = "OrphanBlock",
                    Type = "Gain",
                    Category = "Math",
                    InputPorts = new[] { "input" },
                    OutputPorts = new[] { "output" },
                    Parameters = new List<ParameterDescriptor>(),
                };

                canvas.AddComponent(ctrlDesc, new Point(40, 40));
                canvas.AddComponent(orphanDesc, new Point(300, 40));

                var warnings = PreSimulationValidator.Validate(canvas.Components, Array.Empty<Connection>(), Array.Empty<PlotSignalConfig>());

                // 2 unconnected IRQ inputs + 1 missing StaTable path + 2 isolated components (Ctrl1 & OrphanBlock)
                Assert.Equal(2, warnings.Count(w => w.Code == PreSimWarningCode.UnconnectedIrqInput));
                Assert.Single(warnings, w => w.Code == PreSimWarningCode.MissingStaTablePath);
                Assert.Equal(2, warnings.Count(w => w.Code == PreSimWarningCode.IsolatedComponent));
            });
        }

        [Fact]
        public void WarningDialog_DisplaysExactRowsForEveryWarning()
        {
            GuiSta.Run(() =>
            {
                var warnings = new List<PreSimulationWarning>
                {
                    new PreSimulationWarning { Code = PreSimWarningCode.PlotUnconnected, Category = "Plot", Target = "Gain1.output", Message = "未接続テスト1" },
                    new PreSimulationWarning { Code = PreSimWarningCode.UnconnectedIrqInput, Category = "IRQ", Target = "Ctrl1.irq_DOOR_OPEN", Message = "未接続テスト2" },
                };

                using var dlg = new PreSimulationWarningDialog(warnings);
                var lv = dlg.Controls.OfType<ListView>().Single();
                Assert.Equal(2, lv.Items.Count);
                Assert.Equal("Plot", lv.Items[0].SubItems[0].Text);
                Assert.Equal("Gain1.output", lv.Items[0].SubItems[1].Text);
                Assert.Equal("IRQ", lv.Items[1].SubItems[0].Text);
                Assert.Equal("Ctrl1.irq_DOOR_OPEN", lv.Items[1].SubItems[1].Text);
            });
        }
    }
}
