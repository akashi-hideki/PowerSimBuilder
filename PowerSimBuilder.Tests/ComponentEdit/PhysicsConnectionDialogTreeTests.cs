using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using PowerSimBuilder.ComponentEdit;
using PowerSimBuilder.Physics;
using Xunit;

namespace PowerSimBuilder.Tests.ComponentEdit
{
    /// <summary>
    /// Phase 1c-2b diagnostic tests.
    /// Each test isolates one part of the click-to-highlight pipeline.
    /// </summary>
    [Collection("WinForms")]
    public class PhysicsConnectionDialogTreeTests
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
        // Diagnostic 1: Left ListView exists with 3 groups
        // ============================================================
        [Fact]
        public void Diag1_LeftView_ExistsWithThreeGroups()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string> { "y" },
                    new List<string> { "in_p" }, new List<string> { "out_p" });
                dlg.CreateControl();
                var lv = dlg.Test_ComponentPortsView;
                Assert.NotNull(lv);
                Assert.Equal(3, lv.Groups.Count);
                Assert.Equal("Inputs", lv.Groups[0].Header);
                Assert.Equal("Outputs", lv.Groups[1].Header);
                Assert.Equal("Bus Vars", lv.Groups[2].Header);
            });
        }

        // ============================================================
        // Diagnostic 2: Items populated from component ports
        // ============================================================
        [Fact]
        public void Diag2_LeftView_ItemsMatchPorts()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string> { "y" },
                    new List<string> { "in_p1", "in_p2" }, new List<string> { "out_p1" });
                dlg.CreateControl();
                var lv = dlg.Test_ComponentPortsView;
                // 2 input ports + 1 output port + 0 bus = 3
                Assert.Equal(3, lv.Items.Count);
            });
        }

        // ============================================================
        // Diagnostic 3: Bus item appears when mapping has bus
        // ============================================================
        [Fact]
        public void Diag3_LeftView_HasBusItem_WhenMappingHasBus()
        {
            StaTestRunner.Run(() =>
            {
                var mapping = new PhysicsPortMapping(
                    new Dictionary<string, string>(),
                    new Dictionary<string, string>(),
                    InputBus: new Dictionary<string, string> { ["u"] = "torque" });
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string>(),
                    new List<string> { "in_p" }, new List<string>(),
                    mapping);
                dlg.CreateControl();
                var lv = dlg.Test_ComponentPortsView;
                bool foundBus = false;
                for (int i = 0; i < lv.Items.Count; i++)
                    if (lv.Items[i].Text.Contains("torque")) { foundBus = true; break; }
                Assert.True(foundBus, "Bus 'torque' not found in left view items");
            });
        }

        // ============================================================
        // Diagnostic 4: Handler logic (direct call) highlights bus combo
        // ============================================================
        [Fact]
        public void Diag4_TriggerSelection_HighlightsBusCombo()
        {
            StaTestRunner.Run(() =>
            {
                var mapping = new PhysicsPortMapping(
                    new Dictionary<string, string>(),
                    new Dictionary<string, string>(),
                    InputBus: new Dictionary<string, string> { ["u"] = "torque" });
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string>(),
                    new List<string> { "in_p" }, new List<string>(),
                    mapping);
                dlg.CreateControl();

                var combo = dlg.Test_InputCombos[0];
                Assert.Equal("⚡ torque", combo.SelectedItem?.ToString());

                var lv = dlg.Test_ComponentPortsView;
                for (int i = 0; i < lv.Items.Count; i++)
                {
                    if (lv.Items[i].Text.Contains("torque"))
                    {
                        lv.SelectedIndices.Add(i);
                        break;
                    }
                }

                // Direct handler call (bypasses event wiring)
                dlg.Test_TriggerSelection();

                Assert.Equal(Color.LightYellow, combo.BackColor);
            });
        }

        // ============================================================
        // Diagnostic 5: Handler logic (direct call) highlights port combo
        // ============================================================
        [Fact]
        public void Diag5_TriggerSelection_HighlightsPortCombo()
        {
            StaTestRunner.Run(() =>
            {
                var mapping = new PhysicsPortMapping(
                    new Dictionary<string, string> { ["u"] = "in_p" },
                    new Dictionary<string, string>());
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string>(),
                    new List<string> { "in_p" }, new List<string>(),
                    mapping);
                dlg.CreateControl();

                var combo = dlg.Test_InputCombos[0];
                Assert.Equal("in_p", combo.SelectedItem?.ToString());

                var lv = dlg.Test_ComponentPortsView;
                for (int i = 0; i < lv.Items.Count; i++)
                {
                    if (lv.Items[i].Text.Contains("in_p"))
                    {
                        lv.SelectedIndices.Add(i);
                        break;
                    }
                }

                dlg.Test_TriggerSelection();

                Assert.Equal(Color.LightYellow, combo.BackColor);
            });
        }

        // ============================================================
        // Diagnostic 6: Event wiring - selecting item fires handler
        // (This is the critical test - if Diag4 passes but Diag6 fails,
        // the event wiring is broken)
        // ============================================================
        [Fact]
        public void Diag6_EventSelection_HighlightsBusCombo()
        {
            StaTestRunner.Run(() =>
            {
                var mapping = new PhysicsPortMapping(
                    new Dictionary<string, string>(),
                    new Dictionary<string, string>(),
                    InputBus: new Dictionary<string, string> { ["u"] = "torque" });
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string>(),
                    new List<string> { "in_p" }, new List<string>(),
                    mapping);
                dlg.Show();
                Application.DoEvents(); // create handles + process events

                var combo = dlg.Test_InputCombos[0];
                Assert.Equal("⚡ torque", combo.SelectedItem?.ToString());

                var lv = dlg.Test_ComponentPortsView;
                lv.SelectedIndices.Clear();

                // Select the bus item (should fire ItemSelectionChanged / SelectedIndexChanged)
                for (int i = 0; i < lv.Items.Count; i++)
                {
                    if (lv.Items[i].Text.Contains("torque"))
                    {
                        lv.SelectedIndices.Add(i);
                        break;
                    }
                }

                // Give WinForms a chance to process the event
                Application.DoEvents();

                Assert.Equal(Color.LightYellow, combo.BackColor);
            });
        }

        // ============================================================
        // Diagnostic 7: Add bus var refreshes both views
        // ============================================================
        [Fact]
        public void Diag7_AddBusVar_RefreshesBothViews()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string>(),
                    new List<string> { "in_p" }, new List<string>());
                dlg.CreateControl();

                int leftBefore = dlg.Test_ComponentPortsView.Items.Count;
                int rightBefore = dlg.Test_BusVarsView.Items.Count;
                Assert.Empty(dlg.Test_BusVariables);

                dlg.Test_AddBusVariableAndRefresh("torque");

                int leftAfter = dlg.Test_ComponentPortsView.Items.Count;
                int rightAfter = dlg.Test_BusVarsView.Items.Count;

                Assert.True(leftAfter > leftBefore,
                    $"Left view items: {leftBefore} -> {leftAfter} (expected grow)");
                Assert.True(rightAfter > rightBefore,
                    $"Right view items: {rightBefore} -> {rightAfter} (expected grow)");
                Assert.Single(dlg.Test_BusVariables);
            });
        }

        // ============================================================
        // Diagnostic 8: After AddBusVar, combos contain the new bus
        // ============================================================
        [Fact]
        public void Diag8_AddBusVar_CombosGainBusItem()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string>(),
                    new List<string> { "in_p" }, new List<string>());
                dlg.CreateControl();

                dlg.Test_AddBusVariableAndRefresh("torque");

                var combo = dlg.Test_InputCombos[0];
                bool found = false;
                for (int i = 0; i < combo.Items.Count; i++)
                    if (combo.Items[i].ToString() == "⚡ torque") { found = true; break; }
                Assert.True(found, "Combo does not contain '⚡ torque' after AddBusVar");
            });
        }

// ============================================================
        // Diagnostic 9: Insert (BuildResultMapping) with bus
        // ============================================================
        [Fact]
        public void Diag9_Insert_BuildsMappingWithBus()
        {
            StaTestRunner.Run(() =>
            {
                var mapping = new PhysicsPortMapping(
                    new Dictionary<string, string>(),
                    new Dictionary<string, string>(),
                    InputBus: new Dictionary<string, string> { ["u"] = "torque" });
                using var dlg = MakeDialog(
                    new List<string> { "u" }, new List<string>(),
                    new List<string> { "in_p" }, new List<string>(),
                    mapping);
                dlg.CreateControl();

                dlg.Test_BuildResultMapping();
                var rm = dlg.ResultMapping;

                Assert.Equal("torque", rm.BusForInput("u"));
                Assert.False(rm.Inputs.ContainsKey("u"));
            });
        }
            // ============================================================
        // Diag11-14: detect what resets the highlight after selection
        // ============================================================

        private static PhysicsConnectionDialog MakeBusDialog()
        {
            var mapping = new PhysicsPortMapping(
                new Dictionary<string, string>(),
                new Dictionary<string, string>(),
                InputBus: new Dictionary<string, string> { ["u"] = "torque" });
            var dlg = new PhysicsConnectionDialog(
                "TestModel",
                new List<string> { "u" }, new List<string>(),
                new List<string> { "in_p" }, new List<string>(),
                mapping);
            dlg.Show();
            Application.DoEvents();
            return dlg;
        }

        private static void SelectBusItem(PhysicsConnectionDialog dlg)
        {
            var lv = dlg.Test_ComponentPortsView;
            for (int i = 0; i < lv.Items.Count; i++)
            {
                if (lv.Items[i].Text.Contains("torque"))
                {
                    lv.SelectedIndices.Clear();
                    lv.SelectedIndices.Add(i);
                    break;
                }
            }
            Application.DoEvents();
        }

        [Fact]
        public void Diag11_HighlightSnapshotOverTime()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeBusDialog();
                SelectBusItem(dlg);

                var snapshots = new List<string>();
                for (int i = 0; i < 10; i++)
                {
                    var panel = dlg.Test_GetInputComboPanelBackColor(0);
                    var combo = dlg.Test_GetInputComboBackColor(0);
                    snapshots.Add($"t={i * 100}ms: panel={panel.Name} combo={combo.Name}");
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(100);
                }

                bool allYellow = true;
                foreach (var s in snapshots)
                    if (!s.Contains("LightYellow")) { allYellow = false; break; }

                Assert.True(allYellow,
                    "Highlight reverted over time. Snapshots:\n" +
                    string.Join("\n", snapshots));
            });
        }

        [Fact]
        [Trait("Category", "UI")]  // Focus() hangs on headless CI (no interactive desktop)
        public void Diag12_HighlightSurvivesFocusChange()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeBusDialog();
                SelectBusItem(dlg);

                var before = dlg.Test_GetInputComboPanelBackColor(0);
                Assert.Equal(System.Drawing.Color.LightYellow, before);

                dlg.Test_InputCombos[0].Focus();
                Application.DoEvents();
                System.Threading.Thread.Sleep(50);
                Application.DoEvents();

                var after = dlg.Test_GetInputComboPanelBackColor(0);
                Assert.True(after == System.Drawing.Color.LightYellow,
                    $"Highlight reverted after focus change: {before.Name} -> {after.Name}");
            });
        }

        [Fact]
        public void Diag13_HighlightSurvivesDoubleFire()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeBusDialog();
                SelectBusItem(dlg);

                var initial = dlg.Test_GetInputComboPanelBackColor(0);
                Assert.Equal(System.Drawing.Color.LightYellow, initial);

                dlg.Test_TriggerSelection();
                Application.DoEvents();
                var after1 = dlg.Test_GetInputComboPanelBackColor(0);
                Assert.True(after1 == System.Drawing.Color.LightYellow,
                    $"Double-fire #1: {initial.Name} -> {after1.Name}");

                dlg.Test_TriggerSelection();
                Application.DoEvents();
                var after2 = dlg.Test_GetInputComboPanelBackColor(0);
                Assert.True(after2 == System.Drawing.Color.LightYellow,
                    $"Double-fire #2: {after1.Name} -> {after2.Name}");
            });
        }

        [Fact]
        public void Diag14_HighlightSurvivesRepaint()
        {
            StaTestRunner.Run(() =>
            {
                using var dlg = MakeBusDialog();
                SelectBusItem(dlg);

                var before = dlg.Test_GetInputComboPanelBackColor(0);
                Assert.Equal(System.Drawing.Color.LightYellow, before);

                dlg.Refresh();
                Application.DoEvents();
                System.Threading.Thread.Sleep(50);

                var after = dlg.Test_GetInputComboPanelBackColor(0);
                Assert.True(after == System.Drawing.Color.LightYellow,
                    $"Highlight reverted after Refresh: {before.Name} -> {after.Name}");
            });
        }

}
}
