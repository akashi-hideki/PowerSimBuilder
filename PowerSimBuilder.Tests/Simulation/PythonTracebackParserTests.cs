using System.Linq;
using System.Windows.Forms;
using PowerSimBuilder;
using PowerSimBuilder.Tests.Gui;
using Xunit;

namespace PowerSimBuilder.Tests.Simulation
{
    public class PythonTracebackParserTests
    {
        [Fact]
        public void Parse_MultiFrameRuntimeException_ExtractsExactLocationAndSummary()
        {
            string stderr =
                "Traceback (most recent call last):\n" +
                "  File \"C:\\dev\\demo_main.py\", line 88, in main\n" +
                "    mcu.update(t, dt, sim_data)\n" +
                "  File \"C:\\dev\\OvenMcuUnit\\subsystem.py\", line 170, in update\n" +
                "    self.outputs[\"MCU ADC.sample_count\"] = self._mcu_adc.outputs[\"sample_count\"]\n" +
                "KeyError: 'sample_count'\n";

            var info = PythonTracebackParser.Parse(stderr, 1);

            Assert.Equal(1, info.ExitCode);
            Assert.Equal(2, info.Frames.Count);
            Assert.Equal("subsystem.py", info.FileName);
            Assert.Equal(170, info.LineNumber);
            Assert.Equal("update", info.FunctionName);
            Assert.Equal("KeyError", info.ExceptionType);
            Assert.Equal("'sample_count'", info.ExceptionMessage);
            Assert.Contains("KeyError: 'sample_count'", info.Summary);
            Assert.Contains("subsystem.py:170", info.Summary);
        }

        [Fact]
        public void Parse_SyntaxError_ExtractsLineAndType()
        {
            string stderr =
                "  File \"C:\\dev\\demo_main.py\", line 42\n" +
                "    def broken(:\n" +
                "               ^\n" +
                "SyntaxError: invalid syntax\n";

            var info = PythonTracebackParser.Parse(stderr, 1);

            Assert.Single(info.Frames);
            Assert.Equal("demo_main.py", info.FileName);
            Assert.Equal(42, info.LineNumber);
            Assert.Equal("SyntaxError", info.ExceptionType);
            Assert.Equal("invalid syntax", info.ExceptionMessage);
            Assert.Contains("demo_main.py:42", info.Summary);
        }

        [Fact]
        public void Parse_EmptyStderr_FallsBackToExitCode()
        {
            var info = PythonTracebackParser.Parse("", 1);
            Assert.Empty(info.Frames);
            Assert.Equal(0, info.LineNumber);
            Assert.Contains("Exited with code 1", info.Summary);
        }

        [Fact]
        public void SimulationErrorDialog_DisplaysCallStackAndRawTraceback()
        {
            GuiSta.Run(() =>
            {
                string stderr =
                    "Traceback (most recent call last):\n" +
                    "  File \"C:\\dev\\demo_main.py\", line 12, in main\n" +
                    "    x = 1 / 0\n" +
                    "ZeroDivisionError: division by zero\n";
                var info = PythonTracebackParser.Parse(stderr, 1);
                using var dlg = new SimulationErrorDialog(info);

                var split = dlg.Controls.OfType<SplitContainer>().Single();
                var lv = split.Panel1.Controls.OfType<ListView>().Single();
                var txt = split.Panel2.Controls.OfType<TextBox>().Single();

                Assert.Single(lv.Items);
                Assert.Equal("demo_main.py", lv.Items[0].SubItems[0].Text);
                Assert.Equal("12", lv.Items[0].SubItems[1].Text);
                Assert.Equal("main", lv.Items[0].SubItems[2].Text);
                Assert.Contains("ZeroDivisionError: division by zero", txt.Text);
            });
        }
    }
}
