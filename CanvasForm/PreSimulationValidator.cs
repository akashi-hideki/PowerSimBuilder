using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PowerSimBuilder.ComponentEdit;

namespace PowerSimBuilder
{
    public enum PreSimWarningCode
    {
        PlotMissingComponent,
        PlotMissingPort,
        PlotUnconnected,
        UnconnectedIrqInput,
        IsolatedComponent,
        MissingStaTablePath,
    }

    public sealed class PreSimulationWarning
    {
        public PreSimWarningCode Code { get; init; }
        public string Category { get; init; } = "";
        public string Target { get; init; } = "";
        public string Message { get; init; } = "";
    }

    /// <summary>
    /// Pre-flight diagnostic validator executed before building/running a simulation.
    /// Detects unconnected plot signals, unconnected IRQ inputs, isolated blocks, and missing StaTable files.
    /// </summary>
    public static class PreSimulationValidator
    {
        public static List<PreSimulationWarning> Validate(
            IEnumerable<ComponentControl> components,
            IEnumerable<Connection> connections,
            IEnumerable<PlotSignalConfig> plotSignals)
        {
            var warnings = new List<PreSimulationWarning>();
            var compList = (components ?? Enumerable.Empty<ComponentControl>())
                .Where(c => c?.Descriptor != null)
                .ToList();
            var connList = (connections ?? Enumerable.Empty<Connection>())
                .Where(c => c != null && c.StartComponent != null && c.EndComponent != null)
                .ToList();
            var plotList = (plotSignals ?? Enumerable.Empty<PlotSignalConfig>())
                .Where(p => p != null && p.Enabled)
                .ToList();

            var compByName = new Dictionary<string, ComponentControl>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in compList)
            {
                if (!string.IsNullOrWhiteSpace(c.Descriptor.Name))
                    compByName[c.Descriptor.Name] = c;
            }

            // Build quick lookup sets for incoming/outgoing connections
            var connectedInputs = new HashSet<(ComponentControl Comp, string Port)>();
            var connectedOutputs = new HashSet<(ComponentControl Comp, string Port)>();
            var compsWithAnyConnection = new HashSet<ComponentControl>();
            var compsWithAnyInput = new HashSet<ComponentControl>();

            foreach (var conn in connList)
            {
                connectedOutputs.Add((conn.StartComponent, conn.StartPort ?? ""));
                connectedInputs.Add((conn.EndComponent, conn.EndPort ?? ""));
                compsWithAnyConnection.Add(conn.StartComponent);
                compsWithAnyConnection.Add(conn.EndComponent);
                compsWithAnyInput.Add(conn.EndComponent);
            }

            var plottedComps = new HashSet<ComponentControl>();

            // 1. Check plot signals
            foreach (var sig in plotList)
            {
                string compName = (sig.Component ?? "").Trim();
                string portName = (sig.Port ?? "").Trim();
                if (string.IsNullOrEmpty(compName)) continue;

                if (!compByName.TryGetValue(compName, out var comp))
                {
                    warnings.Add(new PreSimulationWarning
                    {
                        Code = PreSimWarningCode.PlotMissingComponent,
                        Category = "Plot",
                        Target = $"{compName}.{portName}",
                        Message = I18n.T("PreSim.PlotMissingComponent", compName),
                    });
                    continue;
                }

                plottedComps.Add(comp);

                bool isInputSection = string.Equals(sig.Section, "inputs", StringComparison.OrdinalIgnoreCase);
                var inPorts = comp.Descriptor.InputPorts ?? Array.Empty<string>();
                var outPorts = comp.Descriptor.OutputPorts ?? Array.Empty<string>();

                bool portExists = isInputSection
                    ? inPorts.Contains(portName, StringComparer.Ordinal)
                    : outPorts.Contains(portName, StringComparer.Ordinal);

                if (!portExists && !string.IsNullOrEmpty(portName))
                {
                    warnings.Add(new PreSimulationWarning
                    {
                        Code = PreSimWarningCode.PlotMissingPort,
                        Category = "Plot",
                        Target = $"{compName}.{portName}",
                        Message = I18n.T("PreSim.PlotMissingPort", portName, compName),
                    });
                    continue;
                }

                if (isInputSection)
                {
                    if (!connectedInputs.Contains((comp, portName)))
                    {
                        warnings.Add(new PreSimulationWarning
                        {
                            Code = PreSimWarningCode.PlotUnconnected,
                            Category = "Plot",
                            Target = $"{compName}.{portName}",
                            Message = I18n.T("PreSim.PlotUnconnectedInput", compName, portName),
                        });
                    }
                }
                else
                {
                    if (!compsWithAnyConnection.Contains(comp))
                    {
                        warnings.Add(new PreSimulationWarning
                        {
                            Code = PreSimWarningCode.PlotUnconnected,
                            Category = "Plot",
                            Target = $"{compName}.{portName}",
                            Message = I18n.T("PreSim.PlotUnconnectedOutput", compName, portName),
                        });
                    }
                    else if (inPorts.Length > 0 && !compsWithAnyInput.Contains(comp))
                    {
                        warnings.Add(new PreSimulationWarning
                        {
                            Code = PreSimWarningCode.PlotUnconnected,
                            Category = "Plot",
                            Target = $"{compName}.{portName}",
                            Message = I18n.T("PreSim.PlotAllInputsUnconnected", compName),
                        });
                    }
                }
            }

            // 2. Check ControllerBox IRQ inputs & StaTable generated_path
            foreach (var comp in compList)
            {
                if (string.Equals(comp.Descriptor.Type, "ControllerBox", StringComparison.Ordinal))
                {
                    var inPorts = comp.Descriptor.InputPorts ?? Array.Empty<string>();
                    foreach (var p in inPorts)
                    {
                        if (p.StartsWith("irq_", StringComparison.OrdinalIgnoreCase) &&
                            !connectedInputs.Contains((comp, p)))
                        {
                            warnings.Add(new PreSimulationWarning
                            {
                                Code = PreSimWarningCode.UnconnectedIrqInput,
                                Category = "IRQ",
                                Target = $"{comp.Descriptor.Name}.{p}",
                                Message = I18n.T("PreSim.UnconnectedIrqInput", comp.Descriptor.Name, p),
                            });
                        }
                    }

                    string resolvedPath = StaTableIrqCatalog.ResolveGeneratedPythonPath(comp);
                    if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                    {
                        warnings.Add(new PreSimulationWarning
                        {
                            Code = PreSimWarningCode.MissingStaTablePath,
                            Category = "StaTable",
                            Target = comp.Descriptor.Name,
                            Message = I18n.T("PreSim.MissingStaTablePath", comp.Descriptor.Name),
                        });
                    }
                }

                // 3. Isolated components (no connections AND not plotted)
                if (!compsWithAnyConnection.Contains(comp) && !plottedComps.Contains(comp))
                {
                    warnings.Add(new PreSimulationWarning
                    {
                        Code = PreSimWarningCode.IsolatedComponent,
                        Category = "Wiring",
                        Target = comp.Descriptor.Name,
                        Message = I18n.T("PreSim.IsolatedComponent", comp.Descriptor.Name),
                    });
                }
            }

            return warnings;
        }
    }

    /// <summary>
    /// Confirmation dialog displaying pre-simulation warnings before running simulation.
    /// Returns DialogResult.OK to continue, DialogResult.Cancel to go back and fix.
    /// </summary>
    public sealed class PreSimulationWarningDialog : Form
    {
        public PreSimulationWarningDialog(IReadOnlyList<PreSimulationWarning> warnings)
        {
            Text = I18n.T("PreSim.Title");
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(760, 420);
            MinimumSize = new Size(600, 320);
            FormBorderStyle = FormBorderStyle.Sizable;
            ShowInTaskbar = false;

            var lblHeader = new Label
            {
                Dock = DockStyle.Top,
                Height = 44,
                Padding = new Padding(12, 10, 12, 4),
                Text = I18n.T("PreSim.Header", warnings.Count),
                Font = new Font(Font.FontFamily, 9.5f, FontStyle.Bold),
            };

            var listView = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
            };
            listView.Columns.Add(I18n.T("PreSim.ColCategory"), 90);
            listView.Columns.Add(I18n.T("PreSim.ColTarget"), 180);
            listView.Columns.Add(I18n.T("PreSim.ColDetails"), 450);

            foreach (var w in warnings)
            {
                var item = new ListViewItem(w.Category);
                item.SubItems.Add(w.Target);
                item.SubItems.Add(w.Message);
                listView.Items.Add(item);
            }

            var btnPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(10, 8, 10, 8),
            };

            var btnCancel = new Button
            {
                Text = I18n.T("PreSim.BtnCancel"),
                DialogResult = DialogResult.Cancel,
                Width = 120,
                Height = 28,
            };
            var btnContinue = new Button
            {
                Text = I18n.T("PreSim.BtnContinue"),
                DialogResult = DialogResult.OK,
                Width = 140,
                Height = 28,
            };

            btnPanel.Controls.Add(btnCancel);
            btnPanel.Controls.Add(btnContinue);

            Controls.Add(listView);
            Controls.Add(btnPanel);
            Controls.Add(lblHeader);

            AcceptButton = btnContinue;
            CancelButton = btnCancel;
        }
    }
}
