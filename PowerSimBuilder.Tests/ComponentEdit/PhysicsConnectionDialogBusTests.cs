using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using PowerSimBuilder.ComponentEdit;
using PowerSimBuilder.Physics;
using Xunit;

namespace PowerSimBuilder.Tests.ComponentEdit
{
    /// <summary>
    /// Phase 1c-1: PhysicsConnectionDialog ComboBox bus options.
    /// </summary>
    [Collection("WinForms")]
    public class PhysicsConnectionDialogBusTests
    {
        private static PhysicsConnectionDialog MakeDialog(
            List<string> fmuIns, List<string> fmuOuts,
            List<string> compIns, List<string> compOuts,
            PhysicsPortMapping? initial = null)
        {
            return new PhysicsConnectionDialog(
                "TestModel", fmuIns, fmuOuts, compIns, compOuts,
                initial ?? PhysicsPortMapping.Identity);
        }

        [Fact]
        public void Dialog_InputCombo_HasNonePortAndNewBus()
        {
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>());
            var combo = dlg.Test_InputCombos[0];
            Assert.Equal(3, combo.Items.Count);
        }

        [Fact]
        public void Dialog_OutputCombo_HasNonePortAndNewBus()
        {
            using var dlg = MakeDialog(
                new List<string>(), new List<string> { "y" },
                new List<string>(), new List<string> { "angle" });
            var combo = dlg.Test_OutputCombos[0];
            Assert.Equal(3, combo.Items.Count);
        }

        [Fact]
        public void Dialog_WithExistingBus_IncludesBusItem()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["u_d"] = "torque" });
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            var combo = dlg.Test_InputCombos[0];
            Assert.Equal(4, combo.Items.Count);
            Assert.Contains(dlg.Test_BusVariables, v => v == "torque");
        }

        [Fact]
        public void Load_WithExistingBus_SelectsBusItem()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["u_d"] = "torque" });
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            var item = dlg.Test_InputCombos[0].SelectedItem;
            Assert.Equal("\u26a1 torque", item?.ToString());
        }

        [Fact]
        public void Load_WithExistingPort_SelectsPortItem()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string> { ["u_d"] = "voltage_d" },
                new Dictionary<string, string>());
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            var item = dlg.Test_InputCombos[0].SelectedItem;
            Assert.Equal("voltage_d", item?.ToString());
        }

        [Fact]
        public void Load_WithNoMapping_SelectsNone()
        {
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>());
            var item = dlg.Test_InputCombos[0].SelectedItem;
            Assert.Equal("(none)", item?.ToString());
        }

        [Fact]
        public void Build_WithBusSelection_SetsInputBus()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["u_d"] = "torque" });
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            dlg.Test_BuildResultMapping();
            var rm = dlg.ResultMapping;
            Assert.Equal("torque", rm.BusForInput("u_d"));
            Assert.False(rm.Inputs.ContainsKey("u_d"));
        }

        [Fact]
        public void Build_WithPortSelection_SetsInputs()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string> { ["u_d"] = "voltage_d" },
                new Dictionary<string, string>());
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            dlg.Test_BuildResultMapping();
            var rm = dlg.ResultMapping;
            Assert.Equal("voltage_d", rm.Inputs["u_d"]);
            Assert.Null(rm.BusForInput("u_d"));
        }

        [Fact]
        public void Build_WithNoneSelection_OmitsInput()
        {
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>());
            dlg.Test_BuildResultMapping();
            var rm = dlg.ResultMapping;
            Assert.False(rm.Inputs.ContainsKey("u_d"));
            Assert.Null(rm.BusForInput("u_d"));
        }

        [Fact]
        public void AutoSuggest_PreservesBusSelection()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["torque_in"] = "torque" });
            using var dlg = MakeDialog(
                new List<string> { "torque_in" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            dlg.Test_AutoSuggest();
            var item = dlg.Test_InputCombos[0].SelectedItem;
            Assert.Equal("\u26a1 torque", item?.ToString());
        }

        [Fact]
        public void RoundTrip_BusMapping_Survives()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["u"] = "v1" },
                OutputBus: new Dictionary<string, string> { ["y"] = "v2" });
            using var dlg = MakeDialog(
                new List<string> { "u" }, new List<string> { "y" },
                new List<string>(),
                new List<string>(),
                mapping);
            dlg.Test_BuildResultMapping();
            var rm = dlg.ResultMapping;
            Assert.Equal("v1", rm.BusForInput("u"));
            Assert.Equal("v2", rm.BusForOutput("y"));
        }
    }
}