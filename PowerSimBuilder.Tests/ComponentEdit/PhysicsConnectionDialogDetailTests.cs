using System;
using System.Collections.Generic;
using System.Windows.Forms;
using PowerSimBuilder.ComponentEdit;
using PowerSimBuilder.Physics;
using Xunit;

namespace PowerSimBuilder.Tests.ComponentEdit
{
    /// <summary>
    /// Phase 1c-3 + 1c-4: Connection Detail + AutoSuggest bus.
    /// </summary>
    [Collection("WinForms")]
    public class PhysicsConnectionDialogDetailTests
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

        // ============================================================
        // 1c-3: ShowInDetail
        // ============================================================
        [Fact]
        public void Detail_ShowInDetail_UpdatesLabel()
        {
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>());
            dlg.Test_ShowInDetail(true, 0);
            Assert.Contains("FMU Input:", dlg.Test_DetailLabelText);
            Assert.Contains("u_d", dlg.Test_DetailLabelText);
            Assert.Equal((true, 0), dlg.Test_DetailTarget);
        }

        [Fact]
        public void Detail_ShowInDetail_Output()
        {
            using var dlg = MakeDialog(
                new List<string>(), new List<string> { "torque" },
                new List<string>(), new List<string> { "angle" });
            dlg.Test_ShowInDetail(false, 0);
            Assert.Contains("FMU Output:", dlg.Test_DetailLabelText);
            Assert.Contains("torque", dlg.Test_DetailLabelText);
            Assert.Equal((false, 0), dlg.Test_DetailTarget);
        }

        [Fact]
        public void Detail_ShowInDetail_ReflectsCurrentPortSelection()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string> { ["u_d"] = "voltage_d" },
                new Dictionary<string, string>());
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            dlg.Test_ShowInDetail(true, 0);
            // The detail pane should show port = voltage_d
            // Verify by applying and checking combo state remains
            dlg.Test_ApplyDetail();
            Assert.Equal("voltage_d", dlg.Test_InputCombos[0].SelectedItem?.ToString());
        }

        [Fact]
        public void Detail_ShowInDetail_ReflectsCurrentBusSelection()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["u_d"] = "torque" });
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            dlg.Test_ShowInDetail(true, 0);
            dlg.Test_ApplyDetail();
            Assert.Equal("⚡ torque", dlg.Test_InputCombos[0].SelectedItem?.ToString());
        }

        // ============================================================
        // 1c-3: ApplyDetail
        // ============================================================
        [Fact]
        public void Detail_ApplyPort_SetsComboToPort()
        {
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>());
            dlg.Test_ShowInDetail(true, 0);
            dlg.Test_CheckRbPort();
            dlg.Test_SelectDetailPort("voltage_d");
            dlg.Test_ApplyDetail();
            Assert.Equal("voltage_d", dlg.Test_InputCombos[0].SelectedItem?.ToString());
        }

        [Fact]
        public void Detail_ApplyBus_SetsComboToBus()
        {
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>());
            dlg.Test_AddBusVariable("torque");
            dlg.Test_ShowInDetail(true, 0);
            dlg.Test_CheckRbBus();
            dlg.Test_SelectDetailBus("torque");
            dlg.Test_ApplyDetail();
            Assert.Equal("⚡ torque", dlg.Test_InputCombos[0].SelectedItem?.ToString());
        }

        [Fact]
        public void Detail_ApplyNone_ResetsCombo()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string> { ["u_d"] = "voltage_d" },
                new Dictionary<string, string>());
            using var dlg = MakeDialog(
                new List<string> { "u_d" }, new List<string>(),
                new List<string> { "voltage_d" }, new List<string>(),
                mapping);
            dlg.Test_ShowInDetail(true, 0);
            dlg.Test_CheckRbNone();
            dlg.Test_ApplyDetail();
            Assert.Equal("(none)", dlg.Test_InputCombos[0].SelectedItem?.ToString());
        }

        // ============================================================
        // 1c-4: StripPortSuffix
        // ============================================================
        [Theory]
        [InlineData("torque_in", "torque")]
        [InlineData("torque_out", "torque")]
        [InlineData("torque_cmd", "torque")]
        [InlineData("torque_set", "torque")]
        [InlineData("torque_val", "torque")]
        [InlineData("torque_value", "torque")]
        [InlineData("torque_input", "torque")]
        [InlineData("torque_output", "torque")]
        [InlineData("torque", "torque")]
        [InlineData("voltage", "voltage")]
        public void StripPortSuffix_Works(string input, string expected)
        {
            Assert.Equal(expected,
                PhysicsConnectionDialog.Test_StripPortSuffix(input));
        }

        // ============================================================
        // 1c-4: FindBestBusMatch
        // ============================================================
        [Fact]
        public void BusMatch_Exact()
        {
            var vars = new List<string> { "torque", "speed" };
            Assert.Equal("torque",
                PhysicsConnectionDialog.Test_FindBestBusMatch("torque", vars));
        }

        [Fact]
        public void BusMatch_CaseInsensitive()
        {
            var vars = new List<string> { "Torque" };
            Assert.Equal("Torque",
                PhysicsConnectionDialog.Test_FindBestBusMatch("torque", vars));
        }

        [Fact]
        public void BusMatch_StripSuffix_In()
        {
            var vars = new List<string> { "torque" };
            Assert.Equal("torque",
                PhysicsConnectionDialog.Test_FindBestBusMatch("torque_in", vars));
        }

        [Fact]
        public void BusMatch_StripSuffix_Out()
        {
            var vars = new List<string> { "torque" };
            Assert.Equal("torque",
                PhysicsConnectionDialog.Test_FindBestBusMatch("torque_out", vars));
        }

        [Fact]
        public void BusMatch_NoMatch_ReturnsNull()
        {
            var vars = new List<string> { "voltage" };
            Assert.Null(
                PhysicsConnectionDialog.Test_FindBestBusMatch("torque", vars));
        }

        [Fact]
        public void BusMatch_Empty_ReturnsNull()
        {
            Assert.Null(
                PhysicsConnectionDialog.Test_FindBestBusMatch("torque", new List<string>()));
        }
    }
}