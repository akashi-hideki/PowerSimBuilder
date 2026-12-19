using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerSimBuilder
{
    /// <summary>
    /// 生成済み controller_box_powersim.py を解析し、Canvas パレット用の
    /// ComponentDescriptor を動的生成する。
    ///
    /// Task 3-C-6: StaTable XML から生成されたコントローラごとに
    /// 固有のポート構成を持つ Descriptor を作る（α 案）。
    /// </summary>
    public static class ControllerBoxDescriptorBuilder
    {
        // self.globals["x"] の読み取り
        private static readonly Regex ReadBracketRegex =
            new Regex(@"self\.globals\[""([A-Za-z_]\w*)""\]", RegexOptions.Compiled);

        // self.globals.get("x", ...) の読み取り
        private static readonly Regex ReadGetRegex =
            new Regex(@"self\.globals\.get\(\s*""([A-Za-z_]\w*)""", RegexOptions.Compiled);

        // self.globals["x"] = ... の書き込み
        private static readonly Regex WriteRegex =
            new Regex(@"self\.globals\[""([A-Za-z_]\w*)""\]\s*=", RegexOptions.Compiled);

        // 変数名として有効（末尾 _ は動的キー構築の断片なので除外）
        private static readonly Regex ValidVarRegex =
            new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

        // ControllerBox が自動設定するため Input/Output に含めない
        private static readonly HashSet<string> ExcludedFromPorts =
            new HashSet<string>(StringComparer.Ordinal)
        {
            "g_system_tick",
        };

        // A+C (Task 3-C-6+): 変数分類の既定リスト。
        // python_runtime/components/controller_box.py の
        // DEFAULT_INPUT_GLOBALS / DEFAULT_OUTPUT_GLOBALS と同期させること。
        private static readonly HashSet<string> DefaultInputGlobals =
            new HashSet<string>(StringComparer.Ordinal)
        {
            "thermistor_top",
            "thermistor_bottom",
            "thermistor_middle",
            "ir_value",
            "steam_sensor",
            "door_open",
            "mw_anode_current",
            "rx_buf",
            "seq_total",
            "stage_duration",
            "steam_target_temp",
            "mw_target_power",
            "oven_target_temp",
        };

        private static readonly HashSet<string> DefaultOutputGlobals =
            new HashSet<string>(StringComparer.Ordinal)
        {
            "heater_top_duty",
            "heater_middle_duty",
            "heater_bottom_duty",
            "heater_top_on",
            "heater_middle_on",
            "heater_bottom_on",
            "fan_duty",
            "fan_on",
            "pump_on",
            "mag_on",
            "mw_power",
            "error_code",
            "seq_step",
            "stage_mode",
            "boiler_temp",
        };

        // α: "# @variables: name1, name2, ..." 行（Generator が出力）
        private static readonly Regex PortHintRegex =
            new Regex(@"^#\s*@variables\s*:\s*(.+)$",
                RegexOptions.Compiled | RegexOptions.Multiline);

        // Stage 3: GLOBAL_VARIABLES = { ... } ブロック
        private static readonly Regex GlobalVarBlockRegex =
            new Regex(@"^GLOBAL_VARIABLES\s*=\s*\{(?<body>.*?)^\}",
                RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.Singleline);

        private static readonly Regex GlobalVarKeyRegex =
            new Regex(@"""([A-Za-z_]\w*)""\s*:",
                RegexOptions.Compiled);

        public static ComponentDescriptor Build(
            string projectName,
            string generatedPyPath,
            string sourceXmlPath = null,
            IReadOnlyList<string> selectedInputs = null,
            IReadOnlyList<string> selectedOutputs = null,
            bool includeDirectIrqPorts = false)
        {
            if (string.IsNullOrWhiteSpace(projectName))
                throw new ArgumentException("projectName is empty", nameof(projectName));
            if (string.IsNullOrWhiteSpace(generatedPyPath))
                throw new ArgumentException("generatedPyPath is empty", nameof(generatedPyPath));
            if (!File.Exists(generatedPyPath))
                throw new FileNotFoundException("Generated .py not found", generatedPyPath);

            var py = File.ReadAllText(generatedPyPath, Encoding.UTF8);
            var (inputs, outputs) = ExtractPorts(py);

            // Port selection override (docs/SPEC_PORT_SELECTION.md §3.2)
            // null   = 旧挙動（Auto extract の結果をそのまま使用）
            // 非 null = ユーザー選択で上書き（空リスト = 明示的にポート無し）
            if (selectedInputs != null)  inputs  = new List<string>(selectedInputs);
            if (selectedOutputs != null) outputs = new List<string>(selectedOutputs);
            // Invariant: irq_* ports are strictly MCU interrupt INPUTS, never outputs
            outputs = outputs
                .Where(o => !string.IsNullOrWhiteSpace(o) && !o.StartsWith("irq_", StringComparison.OrdinalIgnoreCase))
                .ToList();

            string defaultIrqBindings = "";
            if (includeDirectIrqPorts)
            {
                var (irqPorts, bindings) = ExtractDirectIrqPortsAndBindings(py);
                if (selectedInputs == null)
                {
                    foreach (var p in irqPorts)
                    {
                        if (!inputs.Contains(p, StringComparer.Ordinal))
                            inputs.Add(p);
                    }
                    defaultIrqBindings = bindings;
                }
                else
                {
                    // Respect user's PortSelectorDialog selection: only bind irq_* ports that were actually selected
                    var selectedSet = new HashSet<string>(inputs, StringComparer.Ordinal);
                    var filtered = bindings
                        .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(s => s.Trim())
                        .Where(s =>
                        {
                            int arrow = s.IndexOf("->", StringComparison.Ordinal);
                            return arrow > 0 && selectedSet.Contains(s.Substring(0, arrow).Trim());
                        });
                    defaultIrqBindings = string.Join(", ", filtered);
                }
            }

            var parameters = new List<ParameterDescriptor>
            {
                new ParameterDescriptor
                {
                    Name = "generated_path",
                    Type = "string",
                    DefaultValue = Path.GetFullPath(generatedPyPath),
                },
                new ParameterDescriptor
                {
                    Name = "auto_events",
                    Type = "string",
                    DefaultValue = "",
                },
                new ParameterDescriptor
                {
                    Name = "irq_bindings",
                    Type = "string",
                    DefaultValue = defaultIrqBindings,
                },
            };

        // P4.2: persist port selection into Parameters so that .psbproj
        // round-trips work even without an explicit right-click edit.
        if (selectedInputs != null)
        {
            parameters.Add(new ParameterDescriptor
            {
                Name = "selected_input_ports",
                Type = "string",
                DefaultValue = string.Join(",", selectedInputs),
            });
        }
        if (selectedOutputs != null)
        {
            parameters.Add(new ParameterDescriptor
            {
                Name = "selected_output_ports",
                Type = "string",
                DefaultValue = string.Join(",", selectedOutputs),
            });
        }
        if (selectedInputs != null || selectedOutputs != null)
        {
            parameters.Add(new ParameterDescriptor
            {
                Name = "port_selection_version",
                Type = "string",
                DefaultValue = "1",
            });
        }


            return new ComponentDescriptor
            {
                Name = projectName,
                Type = "ControllerBox",
                Category = "Control",
                Parameters = parameters,
                InputPorts = inputs.ToArray(),
                OutputPorts = outputs.ToArray(),
            };
        }

        public static (List<string> irqPorts, string irqBindings) ExtractDirectIrqPortsAndBindings(string pySource)
        {
            var ports = new List<string>();
            var bindings = new List<string>();
            var usedPorts = new HashSet<string>(StringComparer.Ordinal);
            var schema = PowerSimBuilder.ComponentEdit.StaTableIrqCatalog.ParsePythonSource(pySource ?? "");
            foreach (var kv in schema.Layers)
            {
                string layer = kv.Key;
                foreach (var ev in kv.Value)
                {
                    if (!string.Equals(ev.Delivery, "direct", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string portName = "irq_" + ev.Name;
                    if (!usedPorts.Add(portName))
                    {
                        portName = "irq_" + layer + "_" + ev.Name;
                        if (!usedPorts.Add(portName))
                            continue;
                    }
                    ports.Add(portName);
                    bindings.Add($"{portName}->{layer}:{ev.Name}:direct");
                }
            }
            return (ports, string.Join(", ", bindings));
        }

        private static (List<string> inputs, List<string> outputs) ExtractPorts(string pySource)
        {
            // Stage 1: self.globals[...] を直接解析（完成済み .py 用）
            var (in1, out1) = ExtractFromGlobalsAccess(pySource);
            if (in1.Count + out1.Count > 0) return (in1, out1);

            // Stage 2: "# @variables: ..." マーカー（Generator α で追加）
            var (in2, out2) = ExtractFromPortHints(pySource);
            if (in2.Count + out2.Count > 0) return (in2, out2);

            // Stage 3: GLOBAL_VARIABLES = { ... } + DEFAULT_*_GLOBALS（安全側）
            return ExtractFromGlobalVariables(pySource);
        }

        /// <summary>
        /// PortSelector 用: 3 段の抽出すべてを統合した「全 globals 候補」を返す。
        /// SPEC: docs/SPEC_PORT_SELECTION.md §3.2 / §4
        /// </summary>
        public static IReadOnlyList<string> ExtractGlobalsForSelection(string pySource)
        {
            if (string.IsNullOrEmpty(pySource)) return Array.Empty<string>();
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try { var (i1, o1) = ExtractFromGlobalsAccess(pySource);
                  if (i1 != null) foreach (var s in i1) set.Add(s);
                  if (o1 != null) foreach (var s in o1) set.Add(s); } catch { }
            try { var (i2, o2) = ExtractFromPortHints(pySource);
                  if (i2 != null) foreach (var s in i2) set.Add(s);
                  if (o2 != null) foreach (var s in o2) set.Add(s); } catch { }
            try { var (i3, o3) = ExtractFromGlobalVariables(pySource);
                  if (i3 != null) foreach (var s in i3) set.Add(s);
                  if (o3 != null) foreach (var s in o3) set.Add(s); } catch { }
            try { var (irqPorts, _) = ExtractDirectIrqPortsAndBindings(pySource);
                  if (irqPorts != null) foreach (var s in irqPorts) set.Add(s); } catch { }
            return new List<string>(set);
        }

        private static (List<string> inputs, List<string> outputs) ExtractFromGlobalsAccess(string pySource)
        {
            var readVars = new HashSet<string>(StringComparer.Ordinal);
            var writtenVars = new HashSet<string>(StringComparer.Ordinal);

            foreach (Match m in ReadBracketRegex.Matches(pySource))
                AddIfValid(m.Groups[1].Value, readVars);
            foreach (Match m in ReadGetRegex.Matches(pySource))
                AddIfValid(m.Groups[1].Value, readVars);
            foreach (Match m in WriteRegex.Matches(pySource))
                AddIfValid(m.Groups[1].Value, writtenVars);

            var inputs = readVars
                .Where(v => !writtenVars.Contains(v))
                .OrderBy(v => v, StringComparer.Ordinal)
                .ToList();
            var outputs = writtenVars
                .OrderBy(v => v, StringComparer.Ordinal)
                .ToList();

            return (inputs, outputs);
        }

        private static (List<string> inputs, List<string> outputs) ExtractFromPortHints(string pySource)
        {
            var allNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in PortHintRegex.Matches(pySource))
            {
                foreach (var raw in m.Groups[1].Value.Split(','))
                {
                    var name = raw.Trim();
                    if (!string.IsNullOrEmpty(name))
                        AddIfValid(name, allNames);
                }
            }
            return ClassifyVariables(allNames);
        }

        private static (List<string> inputs, List<string> outputs) ExtractFromGlobalVariables(string pySource)
        {
            var allNames = new HashSet<string>(StringComparer.Ordinal);
            var block = GlobalVarBlockRegex.Match(pySource);
            if (block.Success)
            {
                foreach (Match m in GlobalVarKeyRegex.Matches(block.Groups["body"].Value))
                    AddIfValid(m.Groups[1].Value, allNames);
            }
            return ClassifyVariables(allNames);
        }

        private static (List<string> inputs, List<string> outputs) ClassifyVariables(HashSet<string> allNames)
        {
            var inputs = new List<string>();
            var outputs = new List<string>();

            foreach (var name in allNames.OrderBy(v => v, StringComparer.Ordinal))
            {
                bool isInput = DefaultInputGlobals.Contains(name);
                bool isOutput = DefaultOutputGlobals.Contains(name);

                if (isInput && !isOutput) inputs.Add(name);
                else if (isOutput && !isInput) outputs.Add(name);
                else
                {
                    // 不明 or 両方 → 両側に追加（安全側）
                    inputs.Add(name);
                    outputs.Add(name);
                }
            }
            return (inputs, outputs);
        }

        private static void AddIfValid(string name, HashSet<string> dest)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (!ValidVarRegex.IsMatch(name)) return;
            if (name.EndsWith("_", StringComparison.Ordinal)) return;
            if (ExcludedFromPorts.Contains(name)) return;
            dest.Add(name);
        }
    }
}