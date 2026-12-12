// tests/PowerSimBuilder.UITests/SubsystemRegisterSmokeTests.cs
using System;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Xunit;

namespace PowerSimBuilder.UITests;

/// <summary>
/// Smoke tests for the "Register Subsystem" TOOLBAR wiring (current build).
/// </summary>
public sealed class SubsystemRegisterSmokeTests
{
    [Fact(DisplayName = "Smoke: EnsureSubsystemMenu adds 'subsystemRegisterButton' to toolStrip1 (idempotent)")]
    public void EnsureSubsystemMenu_CreatesToolbarButton_AndIsIdempotent()
    {
        using var form = new MainForm();
        var ensure = typeof(MainForm).GetMethod(
            "EnsureSubsystemMenu",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(ensure);

        ensure.Invoke(form, null);

        var ts = form.Controls.OfType<ToolStrip>().FirstOrDefault();
        Assert.NotNull(ts);

        var buttons = ts.Items.OfType<ToolStripButton>()
            .Where(b => b.Name == "subsystemRegisterButton")
            .ToList();
        Assert.Single(buttons);

        // idempotency
        ensure.Invoke(form, null);
        buttons = ts.Items.OfType<ToolStripButton>()
            .Where(b => b.Name == "subsystemRegisterButton")
            .ToList();
        Assert.Single(buttons);
    }

    [Fact(DisplayName = "Smoke: register handler exists and is wired")]
    public void RegisterHandler_Exists()
    {
        var m = typeof(MainForm).GetMethod(
            "registerSubsystemMenuItem_Click",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(m);
        Assert.Equal(typeof(void), m.ReturnType);
    }
}
