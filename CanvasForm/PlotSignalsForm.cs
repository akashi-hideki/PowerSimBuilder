using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    public sealed class PlotSignalCandidate
    {
        public PlotSignalConfig Config { get; set; } = new PlotSignalConfig();
        public bool IsWired { get; set; }
        public bool IsSubsystemInternal { get; set; }
    }

    public sealed class CanvasPlotBadgeInfo
    {
        public string Component { get; set; } = "";
        public string Port { get; set; } = "";
        public string Section { get; set; } = "outputs";
        public string BadgeText { get; set; } = "";
        public string Label { get; set; } = "";
        public Color Color { get; set; } = Color.OrangeRed;
    }

    /// <summary>
    /// Discovers plot signal candidates from Canvas components/connections,
    /// deduplicates branching outputs, and merges saved user selections.
    /// </summary>
    public static class PlotSignalCatalog
    {
        public static readonly string[] DefaultPalette = new[]
        {
            "#FF5733", "#33FF57", "#3357FF", "#F333FF", "#FF33F3",
            "#33FFF3", "#F3FF33", "#5733FF", "#FF8333", "#33FF83",
        };

        public static readonly string[] LineStyles = new[] { "-", "--", "-.", ":" };

        private static string MakeKey(string comp, string section, string port)
        {
            var sec = string.IsNullOrEmpty(section) ? "outputs" : section.ToLowerInvariant();
            return (comp ?? "").ToLowerInvariant() + "|" + sec + "|" + (port ?? "");
        }

        public static bool AreEquivalentSubsystemAlias(PlotSignalConfig a, PlotSignalConfig b)
        {
            if (a == null || b == null) return false;
            var secA = string.IsNullOrWhiteSpace(a.Section) ? "outputs" : a.Section.Trim();
            var secB = string.IsNullOrWhiteSpace(b.Section) ? "outputs" : b.Section.Trim();
            if (!string.Equals(secA, secB, StringComparison.OrdinalIgnoreCase))
                return false;

            return IsBoundaryMatchForInternal(a, b) || IsBoundaryMatchForInternal(b, a);
        }

        private static bool IsBoundaryMatchForInternal(PlotSignalConfig boundary, PlotSignalConfig internalSig)
        {
            var subComp = (boundary.Component ?? "").Trim();
            var subPort = (boundary.Port ?? "").Trim();
            var childComp = (internalSig.Component ?? "").Trim();
            var childPort = (internalSig.Port ?? "").Trim();
            if (string.IsNullOrEmpty(subComp) || string.IsNullOrEmpty(subPort) ||
                string.IsNullOrEmpty(childComp) || string.IsNullOrEmpty(childPort))
                return false;

            var prefix = subComp + "/";
            if (!childComp.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;

            var remainder = childComp.Substring(prefix.Length).Trim('/');
            if (string.IsNullOrEmpty(remainder))
                return false;

            var expectedPort = remainder.Replace('/', '.') + "." + childPort;
            return string.Equals(subPort, expectedPort, StringComparison.OrdinalIgnoreCase);
        }

        public static List<PlotSignalConfig> BuildAutoSignals(
            List<ComponentControl> componentInstances,
            List<Connection> connections,
            List<ComponentDescriptor> fallbackComponents = null)
        {
            var result = new List<PlotSignalConfig>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (connections != null && connections.Count > 0)
            {
                int colorIndex = 0;
                int lineStyleIndex = 0;
                foreach (var conn in connections)
                {
                    if (conn?.StartComponent == null || string.IsNullOrEmpty(conn.StartPort))
                        continue;

                    var compKey = (conn.StartComponent.InstanceName ?? "").ToLowerInvariant();
                    var port = conn.StartPort;
                    var key = MakeKey(compKey, "outputs", port);
                    if (!seen.Add(key))
                        continue; // deduplicate branching wires from same port

                    result.Add(new PlotSignalConfig
                    {
                        Name = $"{compKey}_{port}",
                        Component = compKey,
                        Port = port,
                        Section = "outputs",
                        Enabled = true,
                        Color = DefaultPalette[colorIndex % DefaultPalette.Length],
                        LineStyle = LineStyles[lineStyleIndex % LineStyles.Length],
                    });
                    colorIndex++;
                    if (colorIndex % 3 == 0) lineStyleIndex++;
                }
                return result;
            }

            if (componentInstances != null && componentInstances.Count > 0)
            {
                int idx = 0;
                foreach (var comp in componentInstances)
                {
                    if (comp == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                    var compKey = comp.InstanceName.ToLowerInvariant();
                    var firstOut = comp.Descriptor?.OutputPorts != null && comp.Descriptor.OutputPorts.Length > 0
                        ? comp.Descriptor.OutputPorts[0]
                        : "output";
                    var key = MakeKey(compKey, "outputs", firstOut);
                    if (!seen.Add(key)) continue;

                    result.Add(new PlotSignalConfig
                    {
                        Name = $"{compKey}_{firstOut}",
                        Component = compKey,
                        Port = firstOut,
                        Section = "outputs",
                        Enabled = true,
                        Color = DefaultPalette[idx % DefaultPalette.Length],
                        LineStyle = "-",
                    });
                    idx++;
                }
                return result;
            }

            if (fallbackComponents != null && fallbackComponents.Count > 0)
            {
                int idx = 0;
                foreach (var desc in fallbackComponents)
                {
                    if (desc == null || string.IsNullOrEmpty(desc.Name)) continue;
                    var compKey = desc.Name.ToLowerInvariant();
                    var firstOut = desc.OutputPorts != null && desc.OutputPorts.Length > 0
                        ? desc.OutputPorts[0]
                        : "output";
                    var key = MakeKey(compKey, "outputs", firstOut);
                    if (!seen.Add(key)) continue;

                    result.Add(new PlotSignalConfig
                    {
                        Name = $"{compKey}_{firstOut}",
                        Component = compKey,
                        Port = firstOut,
                        Section = "outputs",
                        Enabled = true,
                        Color = DefaultPalette[idx % DefaultPalette.Length],
                        LineStyle = "-",
                    });
                    idx++;
                }
            }

            return result;
        }

        public static List<PlotSignalCandidate> BuildSelectableCandidates(
            CanvasManager manager,
            List<PlotSignalConfig> existingSelection,
            bool includeInputs)
        {
            var candidates = new List<PlotSignalCandidate>();
            if (manager == null) return candidates;

            var wiredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var orderedConns = manager.Connections ?? new List<Connection>();
            foreach (var conn in orderedConns)
            {
                if (conn?.StartComponent != null && !string.IsNullOrEmpty(conn.StartPort))
                    wiredKeys.Add(MakeKey(conn.StartComponent.InstanceName, "outputs", conn.StartPort));
                if (conn?.EndComponent != null && !string.IsNullOrEmpty(conn.EndPort))
                    wiredKeys.Add(MakeKey(conn.EndComponent.InstanceName, "inputs", conn.EndPort));
            }

            var allPortsByKey = new Dictionary<string, PlotSignalCandidate>(StringComparer.OrdinalIgnoreCase);
            int colorIdx = 0;

            void RegisterCandidate(string compName, string section, string portName, bool isSubInternal = false, bool? forceWired = null)
            {
                if (string.IsNullOrWhiteSpace(compName) || string.IsNullOrWhiteSpace(portName)) return;
                var compLower = compName.ToLowerInvariant();
                var key = MakeKey(compLower, section, portName);
                if (allPortsByKey.ContainsKey(key)) return;

                bool isWired = forceWired ?? wiredKeys.Contains(key);
                var cfg = new PlotSignalConfig
                {
                    Name = $"{compLower}_{portName}",
                    Component = compLower,
                    Port = portName,
                    Section = section,
                    Enabled = !isSubInternal && isWired && string.Equals(section, "outputs", StringComparison.OrdinalIgnoreCase),
                    Color = DefaultPalette[colorIdx % DefaultPalette.Length],
                    LineStyle = "-",
                };
                colorIdx++;
                allPortsByKey[key] = new PlotSignalCandidate
                {
                    Config = cfg,
                    IsWired = isWired,
                    IsSubsystemInternal = isSubInternal,
                };
            }

            // First register wired outputs in connection order (matching default BuildAutoSignals order)
            foreach (var conn in orderedConns)
            {
                if (conn?.StartComponent != null && !string.IsNullOrEmpty(conn.StartPort))
                    RegisterCandidate(conn.StartComponent.InstanceName, "outputs", conn.StartPort);
            }

            // Next register remaining output ports across all canvas components
            var comps = manager.GetAllComponents() ?? new List<ComponentControl>();
            foreach (var comp in comps)
            {
                if (comp == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                var outputs = comp.Descriptor?.OutputPorts;
                if (outputs != null)
                {
                    foreach (var p in outputs)
                        RegisterCandidate(comp.InstanceName, "outputs", p);
                }
            }

            // Optionally register input ports
            if (includeInputs)
            {
                foreach (var comp in comps)
                {
                    if (comp == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                    var inputs = comp.Descriptor?.InputPorts;
                    if (inputs != null)
                    {
                        foreach (var p in inputs)
                            RegisterCandidate(comp.InstanceName, "inputs", p);
                    }
                }
            }

            // Phase 2B: Recursively discover internal signals inside Subsystem blocks
            var subModelCache = new Dictionary<string, CanvasModel>(StringComparer.OrdinalIgnoreCase);
            var availableDescs = manager.Palette?.AvailableComponents;
            foreach (var comp in comps)
            {
                if (comp?.Descriptor == null || string.IsNullOrEmpty(comp.InstanceName)) continue;
                if (!string.Equals(comp.Descriptor.Type, "Subsystem", StringComparison.OrdinalIgnoreCase))
                    continue;
                RegisterSubsystemInternalCandidates(
                    comp.InstanceName,
                    comp.Descriptor.Name,
                    comp.Descriptor.SubsystemDir,
                    availableDescs,
                    subModelCache,
                    includeInputs,
                    depth: 0,
                    RegisterCandidate);
            }

            // If existingSelection is provided, preserve user's order and settings for matching ports
            var addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingSelection != null && existingSelection.Count > 0)
            {
                foreach (var sel in existingSelection)
                {
                    if (sel == null) continue;
                    var sec = string.IsNullOrEmpty(sel.Section) ? "outputs" : sel.Section;
                    if (!includeInputs && string.Equals(sec, "inputs", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var key = MakeKey(sel.Component, sec, sel.Port);
                    if (!allPortsByKey.TryGetValue(key, out var discovered)) continue;
                    if (!addedKeys.Add(key)) continue;

                    var cloned = sel.Clone();
                    candidates.Add(new PlotSignalCandidate
                    {
                        Config = cloned,
                        IsWired = discovered.IsWired,
                        IsSubsystemInternal = discovered.IsSubsystemInternal,
                    });
                }
            }

            foreach (var kv in allPortsByKey)
            {
                if (addedKeys.Add(kv.Key))
                {
                    // If user already curated selection explicitly, leave newly discovered unwired/extra ports unchecked unless auto
                    if (existingSelection != null && (!kv.Value.IsWired || kv.Value.IsSubsystemInternal))
                        kv.Value.Config.Enabled = false;
                    candidates.Add(kv.Value);
                }
            }

            // Fallback when no connections exist on auto mode: check first output of each component
            if (existingSelection == null && wiredKeys.Count == 0 && candidates.Count > 0)
            {
                var seenComp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in candidates)
                {
                    if (!c.IsSubsystemInternal &&
                        string.Equals(c.Config.Section, "outputs", StringComparison.OrdinalIgnoreCase) &&
                        seenComp.Add(c.Config.Component))
                    {
                        c.Config.Enabled = true;
                    }
                }
            }

            return candidates;
        }

        private static void RegisterSubsystemInternalCandidates(
            string prefixPath,
            string subsystemName,
            string subsystemDir,
            IEnumerable<ComponentDescriptor> availableDescriptors,
            Dictionary<string, CanvasModel> cache,
            bool includeInputs,
            int depth,
            Action<string, string, string, bool, bool?> registerFn)
        {
            if (depth >= 4 || string.IsNullOrWhiteSpace(subsystemName) || string.IsNullOrWhiteSpace(prefixPath))
                return;

            CanvasModel internalModel = LoadInternalSubsystemModel(subsystemName, subsystemDir, availableDescriptors, cache);
            if (internalModel?.Components == null || internalModel.Components.Count == 0)
                return;

            var innerWired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (internalModel.Connections != null)
            {
                foreach (var c in internalModel.Connections)
                {
                    if (c == null) continue;
                    if (c.StartComponentIndex >= 0 && c.StartComponentIndex < internalModel.Components.Count &&
                        !string.IsNullOrEmpty(c.StartPort))
                    {
                        var sc = internalModel.Components[c.StartComponentIndex];
                        if (!string.IsNullOrEmpty(sc?.InstanceName))
                            innerWired.Add(MakeKey(sc.InstanceName, "outputs", c.StartPort));
                    }
                    if (c.EndComponentIndex >= 0 && c.EndComponentIndex < internalModel.Components.Count &&
                        !string.IsNullOrEmpty(c.EndPort))
                    {
                        var dc = internalModel.Components[c.EndComponentIndex];
                        if (!string.IsNullOrEmpty(dc?.InstanceName))
                            innerWired.Add(MakeKey(dc.InstanceName, "inputs", c.EndPort));
                    }
                }
            }

            foreach (var child in internalModel.Components)
            {
                if (child?.Descriptor == null || string.IsNullOrEmpty(child.InstanceName))
                    continue;

                var childPath = prefixPath + "/" + child.InstanceName;
                if (child.Descriptor.OutputPorts != null)
                {
                    foreach (var p in child.Descriptor.OutputPorts)
                    {
                        bool wired = innerWired.Contains(MakeKey(child.InstanceName, "outputs", p));
                        registerFn(childPath, "outputs", p, true, wired);
                    }
                }
                if (includeInputs && child.Descriptor.InputPorts != null)
                {
                    foreach (var p in child.Descriptor.InputPorts)
                    {
                        bool wired = innerWired.Contains(MakeKey(child.InstanceName, "inputs", p));
                        registerFn(childPath, "inputs", p, true, wired);
                    }
                }

                if (string.Equals(child.Descriptor.Type, "Subsystem", StringComparison.OrdinalIgnoreCase))
                {
                    RegisterSubsystemInternalCandidates(
                        childPath,
                        child.Descriptor.Name,
                        child.Descriptor.SubsystemDir,
                        availableDescriptors,
                        cache,
                        includeInputs,
                        depth + 1,
                        registerFn);
                }
            }
        }

        private static CanvasModel LoadInternalSubsystemModel(
            string subsystemName,
            string subsystemDir,
            IEnumerable<ComponentDescriptor> availableDescriptors,
            Dictionary<string, CanvasModel> cache)
        {
            var cacheKey = $"{subsystemName}|{subsystemDir}";
            if (cache.TryGetValue(cacheKey, out var hit))
                return hit;

            CanvasModel loaded = null;
            try
            {
                var resolution = SubsystemSourceResolver.Resolve(subsystemName, subsystemDir);
                if (resolution.HasSourceProject)
                {
                    var (v2, _, _) = ProjectArchive.LoadWithManifest(resolution.SourceProjectPath, extractArtifacts: false);
                    loaded = v2?.ToCanvasModel();
                }
                else if (resolution.HasDemoMainFallback)
                {
                    SubsystemSourceResolver.TryReconstructCanvasModelFromDemoMain(
                        resolution.DemoMainPath, availableDescriptors, out loaded, out _, out _);
                }
            }
            catch
            {
                loaded = null;
            }
            cache[cacheKey] = loaded;
            return loaded;
        }

        public static List<int> ComputeSplitSizes(int count, int maxPerGraph = 4, bool balance = false)
        {
            var result = new List<int>();
            if (count <= 0) return result;
            int per = Math.Max(1, maxPerGraph);
            if (count <= per)
            {
                result.Add(count);
                return result;
            }
            if (balance)
            {
                int k = (count + per - 1) / per;
                int baseCount = count / k;
                int extra = count % k;
                for (int i = 0; i < k; i++)
                    result.Add(baseCount + (i < extra ? 1 : 0));
                return result;
            }
            int full = count / per;
            for (int i = 0; i < full; i++)
                result.Add(per);
            int rem = count % per;
            if (rem > 0)
                result.Add(rem);
            return result;
        }

        private static readonly Regex SignalsBlockRegex = new Regex(
            @"(?<indent>[ \t]*)(['""]signals['""]\s*:\s*\[)(?<body>[\s\S]*?)(\r?\n[ \t]*\])",
            RegexOptions.Compiled);

        private static readonly Regex GlobalSettingsBlockRegex = new Regex(
            @"(?<head>(?<indent>[ \t]*)['""]global_settings['""]\s*:\s*\{)(?<body>[^}]*)(?<tail>\})",
            RegexOptions.Compiled);

        private static readonly Regex SignalDictLineRegex = new Regex(
            @"\{(?<body>[^\r\n{}]+)\}",
            RegexOptions.Compiled);

        private static string EscapePySingle(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
        }

        public static string FormatPlotSignalsBlock(List<PlotSignalConfig> signals, string nl = "\n")
        {
            var sb = new StringBuilder();
            sb.Append("    'signals': [").Append(nl);
            if (signals != null && signals.Count > 0)
            {
                foreach (var sig in signals)
                {
                    if (sig == null) continue;
                    var sigName = EscapePySingle(sig.Name);
                    var compName = EscapePySingle((sig.Component ?? "").ToLowerInvariant());
                    var portName = EscapePySingle(sig.Port);
                    var section = EscapePySingle(string.IsNullOrEmpty(sig.Section) ? "outputs" : sig.Section);
                    var enabled = sig.Enabled ? "True" : "False";
                    var color = EscapePySingle(string.IsNullOrEmpty(sig.Color) ? "#FF5733" : sig.Color);
                    var lineStyle = EscapePySingle(string.IsNullOrEmpty(sig.LineStyle) ? "-" : sig.LineStyle);
                    var ylimPart = "";
                    if (sig.YMin.HasValue && sig.YMax.HasValue && sig.YMin.Value < sig.YMax.Value)
                    {
                        ylimPart = string.Format(
                            CultureInfo.InvariantCulture,
                            ", 'ylim': ({0:G}, {1:G})",
                            sig.YMin.Value,
                            sig.YMax.Value);
                    }
                    sb.Append($"        {{'name': '{sigName}', 'component': '{compName}', 'port': '{portName}', 'section': '{section}', 'enabled': {enabled}, 'color': '{color}', 'line_style': '{lineStyle}'{ylimPart}}},")
                      .Append(nl);
                }
            }
            else
            {
                sb.Append("        # no signals selected").Append(nl);
            }
            sb.Append("    ]");
            return sb.ToString();
        }

        public static string ReplacePlotSignalsInScript(string scriptText, List<PlotSignalConfig> signals)
        {
            if (string.IsNullOrEmpty(scriptText)) return scriptText;
            var nl = scriptText.Contains("\r\n") ? "\r\n" : "\n";
            var m = SignalsBlockRegex.Match(scriptText);
            if (!m.Success) return scriptText;

            var replacement = FormatPlotSignalsBlock(signals, nl);
            return scriptText.Substring(0, m.Index) + replacement + scriptText.Substring(m.Index + m.Length);
        }

        public static string ReplacePlotSettingsInScript(string scriptText, PlotSettingsConfig settings)
        {
            if (string.IsNullOrEmpty(scriptText) || settings == null) return scriptText;
            var cfg = settings.Clone();
            var m = GlobalSettingsBlockRegex.Match(scriptText);
            if (!m.Success) return scriptText;

            var nl = scriptText.Contains("\r\n") ? "\r\n" : "\n";
            var body = m.Groups["body"].Value;

            string UpsertKey(string src, string key, string pyValue)
            {
                var keyPattern = new Regex(
                    $@"^(?<prefix>[ \t]*['""]{Regex.Escape(key)}['""]\s*:\s*)(?<val>[^#\r\n,}}]+)(?<suffix>.*)$",
                    RegexOptions.Multiline);
                if (keyPattern.IsMatch(src))
                {
                    return keyPattern.Replace(src, em =>
                        em.Groups["prefix"].Value + pyValue + em.Groups["suffix"].Value, 1);
                }
                var trimmedEnd = src.TrimEnd();
                bool needsComma = !trimmedEnd.EndsWith(",", StringComparison.Ordinal) &&
                                  !trimmedEnd.EndsWith("{", StringComparison.Ordinal);
                return (needsComma ? trimmedEnd + "," : trimmedEnd) + nl + $"        '{key}': {pyValue}," + nl + "    ";
            }

            body = UpsertKey(body, "layout", $"'{EscapePySingle(cfg.Layout)}'");
            body = UpsertKey(body, "max_per_graph", cfg.MaxPerGraph.ToString(CultureInfo.InvariantCulture));
            body = UpsertKey(body, "balance_graphs", cfg.BalanceGraphs ? "True" : "False");
            body = UpsertKey(body, "start_maximized", cfg.StartMaximized ? "True" : "False");
            body = UpsertKey(body, "title", $"'{EscapePySingle(cfg.Title)}'");
            body = UpsertKey(body, "xlabel", $"'{EscapePySingle(cfg.XLabel)}'");
            body = UpsertKey(body, "ylabel", $"'{EscapePySingle(cfg.YLabel)}'");
            body = UpsertKey(body, "grid", cfg.ShowGrid ? "True" : "False");
            body = UpsertKey(body, "legend_location", $"'{EscapePySingle(cfg.LegendLocation)}'");

            return scriptText.Substring(0, m.Index)
                + m.Groups["head"].Value + body + m.Groups["tail"].Value
                + scriptText.Substring(m.Index + m.Length);
        }

        public static string ReplacePlotConfigInScript(
            string scriptText,
            List<PlotSignalConfig> signals,
            PlotSettingsConfig settings)
        {
            var next = ReplacePlotSignalsInScript(scriptText, signals);
            if (settings != null)
                next = ReplacePlotSettingsInScript(next, settings);
            return next;
        }

        public static List<PlotSignalConfig> ParsePlotSignalsFromScript(string scriptText)
        {
            if (string.IsNullOrEmpty(scriptText)) return null;
            var m = SignalsBlockRegex.Match(scriptText);
            if (!m.Success) return null;

            var body = m.Groups["body"].Value;
            var list = new List<PlotSignalConfig>();
            foreach (Match dm in SignalDictLineRegex.Matches(body))
            {
                var entry = dm.Groups["body"].Value;
                string GetStr(string key, string fallback = "")
                {
                    var km = Regex.Match(entry, $@"['""]{key}['""]\s*:\s*(['""])((?:\\.|(?!\1).)*)\1");
                    return km.Success ? km.Groups[2].Value.Replace("\\'", "'").Replace("\\\\", "\\") : fallback;
                }
                bool GetBool(string key, bool fallback = true)
                {
                    var bm = Regex.Match(entry, $@"['""]{key}['""]\s*:\s*(True|False)", RegexOptions.IgnoreCase);
                    return bm.Success ? string.Equals(bm.Groups[1].Value, "True", StringComparison.OrdinalIgnoreCase) : fallback;
                }

                var comp = GetStr("component");
                var port = GetStr("port");
                if (string.IsNullOrEmpty(comp) || string.IsNullOrEmpty(port)) continue;

                double? yMin = null;
                double? yMax = null;
                var ym = Regex.Match(entry,
                    @"['""]ylim['""]\s*:\s*[\(\[]\s*([-+]?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)\s*,\s*([-+]?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)\s*[\)\]]");
                if (ym.Success &&
                    double.TryParse(ym.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double minV) &&
                    double.TryParse(ym.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double maxV) &&
                    minV < maxV)
                {
                    yMin = minV;
                    yMax = maxV;
                }

                list.Add(new PlotSignalConfig
                {
                    Name = GetStr("name", $"{comp}_{port}"),
                    Component = comp,
                    Port = port,
                    Section = GetStr("section", "outputs"),
                    Enabled = GetBool("enabled", true),
                    Color = GetStr("color", "#FF5733"),
                    LineStyle = GetStr("line_style", "-"),
                    YMin = yMin,
                    YMax = yMax,
                });
            }
            return list.Count > 0 ? list : null;
        }

        public static PlotSettingsConfig ParsePlotSettingsFromScript(string scriptText)
        {
            if (string.IsNullOrEmpty(scriptText)) return null;
            var m = GlobalSettingsBlockRegex.Match(scriptText);
            if (!m.Success) return null;

            var body = m.Groups["body"].Value;
            string GetStr(string key, string fallback)
            {
                var km = Regex.Match(body, $@"['""]{key}['""]\s*:\s*(['""])((?:\\.|(?!\1).)*)\1");
                return km.Success ? km.Groups[2].Value.Replace("\\'", "'").Replace("\\\\", "\\") : fallback;
            }
            int GetInt(string key, int fallback)
            {
                var im = Regex.Match(body, $@"['""]{key}['""]\s*:\s*(\d+)");
                return im.Success && int.TryParse(im.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
                    ? v : fallback;
            }
            bool GetBool(string key, bool fallback)
            {
                var bm = Regex.Match(body, $@"['""]{key}['""]\s*:\s*(True|False)", RegexOptions.IgnoreCase);
                return bm.Success ? string.Equals(bm.Groups[1].Value, "True", StringComparison.OrdinalIgnoreCase) : fallback;
            }

            return new PlotSettingsConfig
            {
                Layout = PlotSettingsConfig.NormalizeLayout(GetStr("layout", "multiaxis")),
                MaxPerGraph = PlotSettingsConfig.ClampMaxPerGraph(GetInt("max_per_graph", 4)),
                BalanceGraphs = GetBool("balance_graphs", false),
                Title = GetStr("title", "Simulation Signals"),
                XLabel = GetStr("xlabel", "Time (s)"),
                YLabel = GetStr("ylabel", "Value"),
                ShowGrid = GetBool("grid", true),
                StartMaximized = GetBool("start_maximized", true),
                LegendLocation = GetStr("legend_location", "upper right"),
            };
        }

        public static Color ParseColorOrDefault(string hex, Color fallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                    return ColorTranslator.FromHtml(hex.Trim());
            }
            catch { }
            return fallback;
        }

        public static List<CanvasPlotBadgeInfo> BuildCanvasBadges(
            CanvasManager manager,
            List<PlotSignalConfig> overrideSignals = null,
            PlotSettingsConfig overrideSettings = null)
        {
            var badges = new List<CanvasPlotBadgeInfo>();
            if (manager == null) return badges;

            var signals = overrideSignals ?? manager.PlotSignals;
            if (signals == null)
            {
                signals = BuildAutoSignals(
                    manager.GetAllComponents(),
                    manager.Connections,
                    manager.UsedComponentDescriptors);
            }
            var enabled = signals.Where(s => s != null && s.Enabled).ToList();
            if (enabled.Count == 0) return badges;

            var settings = (overrideSettings ?? manager.PlotSettings ?? new PlotSettingsConfig()).Clone();
            var layout = PlotSettingsConfig.NormalizeLayout(settings.Layout);

            if (layout == "stacked")
            {
                for (int i = 0; i < enabled.Count; i++)
                {
                    var s = enabled[i];
                    badges.Add(new CanvasPlotBadgeInfo
                    {
                        Component = s.Component ?? "",
                        Port = s.Port ?? "",
                        Section = string.IsNullOrEmpty(s.Section) ? "outputs" : s.Section,
                        BadgeText = $"R{i + 1}",
                        Label = s.Name ?? "",
                        Color = ParseColorOrDefault(s.Color, Color.OrangeRed),
                    });
                }
                return badges;
            }

            if (layout == "overlay")
            {
                for (int i = 0; i < enabled.Count; i++)
                {
                    var s = enabled[i];
                    badges.Add(new CanvasPlotBadgeInfo
                    {
                        Component = s.Component ?? "",
                        Port = s.Port ?? "",
                        Section = string.IsNullOrEmpty(s.Section) ? "outputs" : s.Section,
                        BadgeText = $"#{i + 1}",
                        Label = s.Name ?? "",
                        Color = ParseColorOrDefault(s.Color, Color.OrangeRed),
                    });
                }
                return badges;
            }

            var sizes = ComputeSplitSizes(enabled.Count, settings.MaxPerGraph, settings.BalanceGraphs);
            int pos = 0;
            for (int g = 0; g < sizes.Count; g++)
            {
                int cnt = sizes[g];
                for (int j = 0; j < cnt && pos < enabled.Count; j++, pos++)
                {
                    var s = enabled[pos];
                    badges.Add(new CanvasPlotBadgeInfo
                    {
                        Component = s.Component ?? "",
                        Port = s.Port ?? "",
                        Section = string.IsNullOrEmpty(s.Section) ? "outputs" : s.Section,
                        BadgeText = $"G{g + 1}#{pos + 1}",
                        Label = s.Name ?? "",
                        Color = ParseColorOrDefault(s.Color, Color.OrangeRed),
                    });
                }
            }
            return badges;
        }

        public static bool ToggleSignalSelection(
            CanvasManager manager,
            string componentName,
            string portName,
            string section = "outputs")
        {
            if (manager == null || string.IsNullOrWhiteSpace(componentName) || string.IsNullOrWhiteSpace(portName))
                return false;

            var sec = string.IsNullOrWhiteSpace(section) ? "outputs" : section.Trim().ToLowerInvariant();
            var candidates = BuildSelectableCandidates(
                manager,
                manager.PlotSignals,
                includeInputs: sec == "inputs" ||
                    (manager.PlotSignals != null && manager.PlotSignals.Any(s =>
                        s != null && string.Equals(s.Section, "inputs", StringComparison.OrdinalIgnoreCase))));

            var targetKey = MakeKey(componentName, sec, portName);
            var existing = candidates.FirstOrDefault(c =>
                string.Equals(MakeKey(c.Config.Component, c.Config.Section, c.Config.Port), targetKey, StringComparison.OrdinalIgnoreCase));

            bool nowEnabled;
            if (existing != null)
            {
                existing.Config.Enabled = !existing.Config.Enabled;
                nowEnabled = existing.Config.Enabled;
            }
            else
            {
                var compLower = componentName.Trim().ToLowerInvariant();
                var color = DefaultPalette[candidates.Count % DefaultPalette.Length];
                candidates.Add(new PlotSignalCandidate
                {
                    Config = new PlotSignalConfig
                    {
                        Name = $"{compLower}_{portName.Trim()}",
                        Component = compLower,
                        Port = portName.Trim(),
                        Section = sec,
                        Enabled = true,
                        Color = color,
                        LineStyle = "-",
                    },
                });
                nowEnabled = true;
            }

            manager.PlotSignals = candidates.Select(c => c.Config.Clone()).ToList();
            return nowEnabled;
        }
    }

    /// <summary>
    /// Dialog for choosing which component signals are plotted, their display
    /// order (4 signals per graph), labels, colors, and line styles.
    /// </summary>
    public sealed class PlotSignalsForm : Form
    {
        private readonly CanvasManager _manager;
        private readonly string _presetStorePath;
        private readonly Label _lblHint;
        private readonly TextBox _txtSearch;
        private readonly CheckBox _chkIncludeInputs;
        private readonly TabControl _tabSection;
        private readonly ComboBox _cmbPreset;
        private readonly Button _btnSavePreset;
        private readonly Button _btnDeletePreset;
        private readonly ComboBox _cmbLayout;
        private readonly NumericUpDown _numMaxPerGraph;
        private readonly CheckBox _chkBalance;
        private readonly CheckBox _chkGrid;
        private readonly CheckBox _chkMaximized;
        private readonly TextBox _txtTitle;
        private readonly TextBox _txtXLabel;
        private readonly TextBox _txtYLabel;
        private readonly DataGridView _grid;
        private readonly Label _lblSummary;
        private readonly Button _btnMoveUp;
        private readonly Button _btnMoveDown;
        private readonly Button _btnWiredOnly;
        private readonly Button _btnAllOutputs;
        private readonly Button _btnClearAll;
        private readonly Button _btnAutoReset;
        private readonly Button _btnOk;
        private readonly Button _btnCancel;

        private List<PlotSignalCandidate> _items = new List<PlotSignalCandidate>();
        private PlotSettingsConfig _settings = new PlotSettingsConfig();
        private List<PlotPresetEntry> _presets = new List<PlotPresetEntry>();
        private bool _populating;
        private bool _suppressPresetApply;

        public List<PlotSignalConfig> ResultSignals { get; private set; }
        public PlotSettingsConfig ResultSettings { get; private set; }
        public bool ResetToAuto { get; private set; }
        public event Action<PlotSignalConfig> SignalRowFocused;
        public event Action<List<PlotSignalConfig>, PlotSettingsConfig> LivePreviewChanged;

        public PlotSignalsForm(
            CanvasManager manager,
            List<PlotSignalConfig> currentSelection,
            PlotSettingsConfig currentSettings = null,
            string presetStorePath = null)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _presetStorePath = presetStorePath;
            _settings = (currentSettings ?? new PlotSettingsConfig()).Clone();

            bool startWithInputs = currentSelection != null &&
                currentSelection.Any(s => s != null && string.Equals(s.Section, "inputs", StringComparison.OrdinalIgnoreCase));

            Text = T("PlotSignals.Title", "Select Plot Signals");
            ClientSize = new Size(1060, 660);
            MinimumSize = new Size(880, 500);
            StartPosition = FormStartPosition.CenterParent;
            int cw = ClientSize.Width;

            var topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Size = new Size(cw, 62),
                Padding = new Padding(10, 8, 10, 4),
            };
            _lblHint = new Label
            {
                Location = new Point(10, 8),
                Size = new Size(cw - 20, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Text = T("PlotSignals.Hint", "Check signals to plot. Checked signals are grouped in sets of 4 per graph in order (#1-4 = Graph 1, #5-8 = Graph 2)."),
            };
            var lblFilter = new Label
            {
                Location = new Point(10, 34),
                AutoSize = true,
                Text = T("PlotSignals.FilterLabel", "Filter:"),
            };
            _txtSearch = new TextBox
            {
                Location = new Point(62, 31),
                Size = new Size(240, 23),
                PlaceholderText = T("PlotSignals.FilterPlaceholder", "Component, port, or label..."),
            };
            _txtSearch.TextChanged += (_, __) => PopulateGrid();

            _chkIncludeInputs = new CheckBox
            {
                Location = new Point(320, 33),
                AutoSize = true,
                Checked = true,
                Visible = false,
                Text = T("PlotSignals.IncludeInputs", "Include Input Ports"),
            };

            topPanel.Controls.AddRange(new Control[] { _lblHint, lblFilter, _txtSearch, _chkIncludeInputs });

            _tabSection = new TabControl
            {
                Name = "tabPlotSection",
                Dock = DockStyle.Top,
                Height = 28,
            };
            _tabSection.TabPages.Add(new TabPage(T("PlotSignals.TabOutputs", "Outputs")) { Name = "tabOutputs" });
            _tabSection.TabPages.Add(new TabPage(T("PlotSignals.TabInputs", "Inputs")) { Name = "tabInputs" });
            _tabSection.SelectedIndexChanged += (_, __) => PopulateGrid();

            var settingsGroup = new Panel
            {
                Name = "pnlGraphSettings",
                Dock = DockStyle.Top,
                Size = new Size(cw, 74),
                Padding = new Padding(10, 4, 10, 4),
                BackColor = Color.FromArgb(247, 249, 252),
                BorderStyle = BorderStyle.FixedSingle,
            };

            var lblPreset = new Label
            {
                Location = new Point(10, 12),
                AutoSize = true,
                Text = T("PlotSignals.PresetLabel", "Preset:"),
            };
            _cmbPreset = new ComboBox
            {
                Name = "cmbPlotPreset",
                AccessibleName = "cmbPlotPreset",
                Location = new Point(62, 8),
                Size = new Size(210, 23),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            _btnSavePreset = new Button
            {
                Name = "btnPlotSavePreset",
                AccessibleName = "btnPlotSavePreset",
                Text = T("PlotSignals.BtnSavePreset", "Save Preset..."),
                Location = new Point(278, 7),
                Size = new Size(96, 25),
            };
            _btnDeletePreset = new Button
            {
                Name = "btnPlotDeletePreset",
                AccessibleName = "btnPlotDeletePreset",
                Text = T("PlotSignals.BtnDeletePreset", "Delete"),
                Location = new Point(379, 7),
                Size = new Size(64, 25),
                Enabled = false,
            };

            var lblLayout = new Label
            {
                Location = new Point(458, 12),
                AutoSize = true,
                Text = T("PlotSignals.LayoutLabel", "Layout:"),
            };
            _cmbLayout = new ComboBox
            {
                Name = "cmbPlotLayout",
                AccessibleName = "cmbPlotLayout",
                Location = new Point(512, 8),
                Size = new Size(118, 23),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            _cmbLayout.Items.AddRange(new object[] { "multiaxis", "stacked", "overlay" });

            var lblMaxPer = new Label
            {
                Location = new Point(644, 12),
                AutoSize = true,
                Text = T("PlotSignals.MaxPerGraphLabel", "Max/Graph:"),
            };
            _numMaxPerGraph = new NumericUpDown
            {
                Name = "numPlotMaxPerGraph",
                AccessibleName = "numPlotMaxPerGraph",
                Location = new Point(724, 9),
                Size = new Size(48, 23),
                Minimum = 1,
                Maximum = 8,
                Value = 4,
            };
            _chkBalance = new CheckBox
            {
                Name = "chkPlotBalance",
                AccessibleName = "chkPlotBalance",
                Location = new Point(784, 11),
                AutoSize = true,
                Text = T("PlotSignals.BalanceLabel", "Balance"),
            };
            _chkGrid = new CheckBox
            {
                Name = "chkPlotGrid",
                AccessibleName = "chkPlotGrid",
                Location = new Point(868, 11),
                AutoSize = true,
                Text = T("PlotSignals.GridLabel", "Grid"),
            };

            var lblTitle = new Label
            {
                Location = new Point(10, 44),
                AutoSize = true,
                Text = T("PlotSignals.TitleLabel", "Title:"),
            };
            _txtTitle = new TextBox
            {
                Name = "txtPlotTitle",
                AccessibleName = "txtPlotTitle",
                Location = new Point(62, 41),
                Size = new Size(210, 23),
            };
            var lblX = new Label
            {
                Location = new Point(284, 44),
                AutoSize = true,
                Text = T("PlotSignals.XLabel", "X Label:"),
            };
            _txtXLabel = new TextBox
            {
                Name = "txtPlotXLabel",
                AccessibleName = "txtPlotXLabel",
                Location = new Point(342, 41),
                Size = new Size(130, 23),
            };
            var lblY = new Label
            {
                Location = new Point(486, 44),
                AutoSize = true,
                Text = T("PlotSignals.YLabel", "Y Label:"),
            };
            _txtYLabel = new TextBox
            {
                Name = "txtPlotYLabel",
                AccessibleName = "txtPlotYLabel",
                Location = new Point(544, 41),
                Size = new Size(130, 23),
            };
            _chkMaximized = new CheckBox
            {
                Name = "chkPlotMaximized",
                AccessibleName = "chkPlotMaximized",
                Location = new Point(692, 43),
                AutoSize = true,
                Text = T("PlotSignals.MaximizedLabel", "Start Maximized"),
            };

            settingsGroup.Controls.AddRange(new Control[]
            {
                lblPreset, _cmbPreset, _btnSavePreset, _btnDeletePreset,
                lblLayout, _cmbLayout, lblMaxPer, _numMaxPerGraph, _chkBalance, _chkGrid,
                lblTitle, _txtTitle, lblX, _txtXLabel, lblY, _txtYLabel, _chkMaximized,
            });

            _grid = new DataGridView
            {
                Name = "gridSignals",
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                RowHeadersVisible = false,
                EditMode = DataGridViewEditMode.EditOnEnter,
                BackgroundColor = SystemColors.Window,
            };

            var colEnabled = new DataGridViewCheckBoxColumn
            {
                Name = "colEnabled",
                HeaderText = T("PlotSignals.ColPlot", "Plot"),
                Width = 48,
            };
            var colGroup = new DataGridViewTextBoxColumn
            {
                Name = "colGroup",
                HeaderText = T("PlotSignals.ColGroup", "Graph #"),
                ReadOnly = true,
                Width = 78,
            };
            var colComp = new DataGridViewTextBoxColumn
            {
                Name = "colComp",
                HeaderText = T("PlotSignals.ColComponent", "Component"),
                ReadOnly = true,
                Width = 130,
            };
            var colPort = new DataGridViewTextBoxColumn
            {
                Name = "colPort",
                HeaderText = T("PlotSignals.ColPort", "Port"),
                ReadOnly = true,
                Width = 145,
            };
            var colSection = new DataGridViewTextBoxColumn
            {
                Name = "colSection",
                HeaderText = T("PlotSignals.ColKind", "Kind"),
                ReadOnly = true,
                Width = 70,
            };
            var colWired = new DataGridViewTextBoxColumn
            {
                Name = "colWired",
                HeaderText = T("PlotSignals.ColWiring", "Wiring"),
                ReadOnly = true,
                Width = 72,
            };
            var colLabel = new DataGridViewTextBoxColumn
            {
                Name = "colLabel",
                HeaderText = T("PlotSignals.ColLabel", "Signal Label"),
                MinimumWidth = 100,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            };
            var colYMin = new DataGridViewTextBoxColumn
            {
                Name = "colYMin",
                HeaderText = T("PlotSignals.ColYMin", "Y Min"),
                Width = 60,
            };
            var colYMax = new DataGridViewTextBoxColumn
            {
                Name = "colYMax",
                HeaderText = T("PlotSignals.ColYMax", "Y Max"),
                Width = 60,
            };
            var colColor = new DataGridViewButtonColumn
            {
                Name = "colColor",
                HeaderText = T("PlotSignals.ColColor", "Color"),
                Width = 72,
                FlatStyle = FlatStyle.Flat,
            };
            var colStyle = new DataGridViewComboBoxColumn
            {
                Name = "colStyle",
                HeaderText = T("PlotSignals.ColStyle", "Style"),
                Width = 64,
            };
            colStyle.Items.AddRange("-", "--", "-.", ":");

            _grid.Columns.AddRange(new DataGridViewColumn[]
            {
                colEnabled, colGroup, colComp, colPort, colSection, colWired, colLabel, colYMin, colYMax, colColor, colStyle
            });
            _grid.CurrentCellDirtyStateChanged += (_, __) =>
            {
                if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell)
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellContentClick += (_, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 &&
                    _grid.Columns[e.ColumnIndex].Name == "colEnabled" &&
                    _grid.IsCurrentCellDirty)
                {
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                }
            };
            _grid.CellValueChanged += Grid_CellValueChanged;
            _grid.CellClick += Grid_CellClick;
            _grid.SelectionChanged += (_, __) => EmitFocusedSignalRow();

            var rightPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                Width = 155,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(8, 10, 8, 8),
            };
            _btnMoveUp = new Button { Name = "btnPlotMoveUp", Text = T("PlotSignals.BtnMoveUp", "Move Up"), Width = 135, Height = 28 };
            _btnMoveDown = new Button { Name = "btnPlotMoveDown", Text = T("PlotSignals.BtnMoveDown", "Move Down"), Width = 135, Height = 28 };
            _btnWiredOnly = new Button { Name = "btnPlotWiredOnly", Text = T("PlotSignals.BtnWiredOnly", "Wired Only"), Width = 135, Height = 28 };
            _btnAllOutputs = new Button { Name = "btnPlotAllOutputs", Text = T("PlotSignals.BtnAllOutputs", "All Outputs"), Width = 135, Height = 28 };
            _btnClearAll = new Button { Name = "btnPlotClearAll", Text = T("PlotSignals.BtnClearAll", "Clear All"), Width = 135, Height = 28 };
            _btnAutoReset = new Button { Name = "btnPlotResetAuto", Text = T("PlotSignals.BtnResetAuto", "Reset to Auto"), Width = 135, Height = 28 };

            _btnMoveUp.Click += (_, __) => MoveSelected(-1);
            _btnMoveDown.Click += (_, __) => MoveSelected(+1);
            _btnWiredOnly.Click += (_, __) => ApplyBulkSelection(wiredOnly: true, enableAllOutputs: false);
            _btnAllOutputs.Click += (_, __) => ApplyBulkSelection(wiredOnly: false, enableAllOutputs: true);
            _btnClearAll.Click += (_, __) => ApplyBulkSelection(wiredOnly: false, enableAllOutputs: false);
            _btnAutoReset.Click += (_, __) =>
            {
                ResetToAuto = true;
                ResultSignals = null;
                ResultSettings = null;
                DialogResult = DialogResult.OK;
                Close();
            };

            rightPanel.Controls.AddRange(new Control[]
            {
                _btnMoveUp, _btnMoveDown,
                new Label { Height = 8, Width = 135 },
                _btnWiredOnly, _btnAllOutputs, _btnClearAll,
                new Label { Height = 8, Width = 135 },
                _btnAutoReset,
            });

            var bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Size = new Size(cw, 46),
                Padding = new Padding(10, 8, 10, 8),
            };
            _lblSummary = new Label
            {
                Name = "lblPlotSignalsSummary",
                Location = new Point(10, 14),
                Size = new Size(cw - 224, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            _btnOk = new Button
            {
                Name = "btnPlotSignalsOk",
                AccessibleName = "btnPlotSignalsOk",
                Text = T("Common.BtnOk", "OK"),
                Width = 90,
                Height = 28,
                Location = new Point(cw - 202, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
            };
            _btnOk.Click += (_, __) =>
            {
                SyncGridValuesToItems();
                SyncSettingsFromControls();
                ResetToAuto = false;
                ResultSignals = _items.Select(i => i.Config.Clone()).ToList();
                ResultSettings = _settings.Clone();
                DialogResult = DialogResult.OK;
                Close();
            };
            _btnCancel = new Button
            {
                Name = "btnPlotSignalsCancel",
                AccessibleName = "btnPlotSignalsCancel",
                Text = T("Common.BtnCancel", "Cancel"),
                Width = 90,
                Height = 28,
                Location = new Point(cw - 102, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                DialogResult = DialogResult.Cancel,
            };
            bottomPanel.Controls.AddRange(new Control[] { _lblSummary, _btnOk, _btnCancel });
            AcceptButton = _btnOk;
            CancelButton = _btnCancel;

            Controls.Add(_grid);
            Controls.Add(_tabSection);
            Controls.Add(rightPanel);
            Controls.Add(settingsGroup);
            Controls.Add(topPanel);
            Controls.Add(bottomPanel);

            _cmbLayout.SelectedIndexChanged += (_, __) => OnLayoutSettingsControlChanged();
            _numMaxPerGraph.ValueChanged += (_, __) => OnLayoutSettingsControlChanged();
            _chkBalance.CheckedChanged += (_, __) => OnLayoutSettingsControlChanged();
            _chkGrid.CheckedChanged += (_, __) => SyncSettingsFromControls();
            _chkMaximized.CheckedChanged += (_, __) => SyncSettingsFromControls();
            _txtTitle.TextChanged += (_, __) => SyncSettingsFromControls();
            _txtXLabel.TextChanged += (_, __) => SyncSettingsFromControls();
            _txtYLabel.TextChanged += (_, __) => SyncSettingsFromControls();
            _cmbPreset.SelectedIndexChanged += (_, __) => ApplySelectedPreset();
            _btnSavePreset.Click += (_, __) => OnSavePresetClicked();
            _btnDeletePreset.Click += (_, __) => OnDeletePresetClicked();

            _items = PlotSignalCatalog.BuildSelectableCandidates(_manager, currentSelection, includeInputs: true);
            RefreshPresetCombo();
            ApplySettingsToControls(_settings);
            PopulateGrid();
        }

        private static string T(string key, string fallback)
        {
            var s = I18n.T(key);
            return string.IsNullOrEmpty(s) || s == key || (s.StartsWith("[") && s.EndsWith("]")) ? fallback : s;
        }

        private void RebuildFromCanvasKeepingEdits()
        {
            var snapshot = _items.Select(i => i.Config.Clone()).ToList();
            _items = PlotSignalCatalog.BuildSelectableCandidates(_manager, snapshot, _chkIncludeInputs.Checked);
            PopulateGrid();
        }

        private Dictionary<PlotSignalCandidate, string> BuildGroupLabelMap(out int graphCount)
        {
            var map = new Dictionary<PlotSignalCandidate, string>();
            var enabled = _items.Where(i => i.Config.Enabled).ToList();
            var layout = PlotSettingsConfig.NormalizeLayout(_settings?.Layout);

            if (enabled.Count == 0)
            {
                graphCount = 0;
                return map;
            }

            if (layout == "stacked")
            {
                graphCount = enabled.Count;
                for (int i = 0; i < enabled.Count; i++)
                    map[enabled[i]] = $"#{i + 1} (Row {i + 1})";
            }
            else if (layout == "overlay")
            {
                graphCount = 1;
                for (int i = 0; i < enabled.Count; i++)
                    map[enabled[i]] = $"#{i + 1} (Overlay)";
            }
            else
            {
                var sizes = PlotSignalCatalog.ComputeSplitSizes(
                    enabled.Count,
                    _settings?.MaxPerGraph ?? 4,
                    _settings?.BalanceGraphs ?? false);
                graphCount = sizes.Count;
                int pos = 0;
                for (int g = 0; g < sizes.Count; g++)
                {
                    int cnt = sizes[g];
                    for (int j = 0; j < cnt && pos < enabled.Count; j++, pos++)
                        map[enabled[pos]] = $"#{pos + 1} (G{g + 1})";
                }
            }
            return map;
        }

        private void PopulateGrid()
        {
            _populating = true;
            try
            {
                _grid.Rows.Clear();
                var query = (_txtSearch.Text ?? "").Trim();
                var groupMap = BuildGroupLabelMap(out int graphCount);

                var targetSection = _tabSection != null && _tabSection.SelectedIndex == 1 ? "inputs" : "outputs";
                if (_tabSection != null && _tabSection.TabPages.Count >= 2)
                {
                    int outTotal = _items.Count(i => !string.Equals(i.Config.Section, "inputs", StringComparison.OrdinalIgnoreCase));
                    int outOn = _items.Count(i => !string.Equals(i.Config.Section, "inputs", StringComparison.OrdinalIgnoreCase) && i.Config.Enabled);
                    int inTotal = _items.Count(i => string.Equals(i.Config.Section, "inputs", StringComparison.OrdinalIgnoreCase));
                    int inOn = _items.Count(i => string.Equals(i.Config.Section, "inputs", StringComparison.OrdinalIgnoreCase) && i.Config.Enabled);
                    _tabSection.TabPages[0].Text = $"{T("PlotSignals.TabOutputs", "Outputs")} ({outOn}/{outTotal})";
                    _tabSection.TabPages[1].Text = $"{T("PlotSignals.TabInputs", "Inputs")} ({inOn}/{inTotal})";
                }

                foreach (var item in _items)
                {
                    var cfg = item.Config;
                    var sec = string.IsNullOrWhiteSpace(cfg.Section) ? "outputs" : cfg.Section.Trim().ToLowerInvariant();
                    if (!string.Equals(sec, targetSection, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string groupText = cfg.Enabled && groupMap.TryGetValue(item, out var gt) ? gt : "";

                    if (!string.IsNullOrEmpty(query))
                    {
                        bool match =
                            (cfg.Component ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (cfg.Port ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (cfg.Name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!match) continue;
                    }

                    int rowIdx = _grid.Rows.Add(
                        cfg.Enabled,
                        groupText,
                        cfg.Component,
                        cfg.Port,
                        cfg.Section,
                        item.IsWired ? T("PlotSignals.Wired", "Wired") : T("PlotSignals.Unwired", "Unwired"),
                        cfg.Name,
                        cfg.YMin.HasValue ? cfg.YMin.Value.ToString("G", CultureInfo.InvariantCulture) : "",
                        cfg.YMax.HasValue ? cfg.YMax.Value.ToString("G", CultureInfo.InvariantCulture) : "",
                        cfg.Color,
                        string.IsNullOrEmpty(cfg.LineStyle) ? "-" : cfg.LineStyle);

                    var row = _grid.Rows[rowIdx];
                    row.Tag = item;
                    ApplyColorCellStyle(row, cfg.Color);
                }

                UpdateSummary(graphCount);
                EmitLivePreview();
            }
            finally
            {
                _populating = false;
            }
        }

        private void UpdateGroupLabels()
        {
            _populating = true;
            try
            {
                var orderMap = BuildGroupLabelMap(out int graphCount);
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    if (row.Tag is PlotSignalCandidate cand)
                    {
                        row.Cells["colGroup"].Value = cand.Config.Enabled && orderMap.TryGetValue(cand, out var text)
                            ? text
                            : "";
                    }
                }
                UpdateSummary(graphCount);
                EmitLivePreview();
            }
            finally
            {
                _populating = false;
            }
        }

        private void EmitFocusedSignalRow()
        {
            if (_populating) return;
            try
            {
                DataGridViewRow row = _grid.CurrentRow;
                if (row == null && _grid.SelectedRows.Count > 0)
                    row = _grid.SelectedRows[0];
                if (row?.Tag is PlotSignalCandidate cand)
                {
                    SignalRowFocused?.Invoke(cand.Config.Clone());
                }
            }
            catch { }
        }

        private void EmitLivePreview()
        {
            try
            {
                LivePreviewChanged?.Invoke(
                    _items.Select(i => i.Config.Clone()).ToList(),
                    _settings?.Clone());
            }
            catch { }
        }

        private void UpdateSummary(int? precomputedGraphCount = null)
        {
            int selectedCount = _items.Count(i => i.Config.Enabled);
            int graphCount;
            if (precomputedGraphCount.HasValue)
            {
                graphCount = precomputedGraphCount.Value;
            }
            else
            {
                BuildGroupLabelMap(out graphCount);
            }
            var layout = PlotSettingsConfig.NormalizeLayout(_settings?.Layout);
            _lblSummary.Text = string.Format(
                CultureInfo.InvariantCulture,
                T("PlotSignals.SummaryWithLayout", "Selected: {0} / {1} signals ({2} graph(s), {3})"),
                selectedCount, _items.Count, graphCount, layout);
        }

        private static double? ParseNullableDouble(object val)
        {
            var s = Convert.ToString(val)?.Trim() ?? "";
            if (string.IsNullOrEmpty(s)) return null;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) &&
                !double.IsNaN(d) && !double.IsInfinity(d))
                return d;
            return null;
        }

        private void Grid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_populating || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var row = _grid.Rows[e.RowIndex];
            if (!(row.Tag is PlotSignalCandidate cand)) return;

            var colName = _grid.Columns[e.ColumnIndex].Name;
            if (colName == "colEnabled")
            {
                bool enabled = Convert.ToBoolean(row.Cells["colEnabled"].Value ?? false);
                cand.Config.Enabled = enabled;
                if (enabled)
                {
                    var disabledSet = new HashSet<PlotSignalCandidate>();
                    foreach (var otherItem in _items)
                    {
                        if (otherItem == null || ReferenceEquals(otherItem, cand)) continue;
                        if (otherItem.Config.Enabled &&
                            PlotSignalCatalog.AreEquivalentSubsystemAlias(cand.Config, otherItem.Config))
                        {
                            otherItem.Config.Enabled = false;
                            disabledSet.Add(otherItem);
                        }
                    }

                    if (disabledSet.Count > 0)
                    {
                        _populating = true;
                        try
                        {
                            foreach (DataGridViewRow otherRow in _grid.Rows)
                            {
                                if (otherRow.Tag is PlotSignalCandidate otherCand && disabledSet.Contains(otherCand))
                                    otherRow.Cells["colEnabled"].Value = false;
                            }
                        }
                        finally
                        {
                            _populating = false;
                        }
                    }
                }
                UpdateGroupLabels();
            }
            else if (colName == "colLabel")
            {
                var label = Convert.ToString(row.Cells["colLabel"].Value) ?? "";
                cand.Config.Name = string.IsNullOrWhiteSpace(label)
                    ? $"{cand.Config.Component}_{cand.Config.Port}"
                    : label.Trim();
            }
            else if (colName == "colYMin")
            {
                cand.Config.YMin = ParseNullableDouble(row.Cells["colYMin"].Value);
            }
            else if (colName == "colYMax")
            {
                cand.Config.YMax = ParseNullableDouble(row.Cells["colYMax"].Value);
            }
            else if (colName == "colStyle")
            {
                cand.Config.LineStyle = Convert.ToString(row.Cells["colStyle"].Value) ?? "-";
            }
        }

        private void Grid_CellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (_grid.Columns[e.ColumnIndex].Name != "colColor") return;

            var row = _grid.Rows[e.RowIndex];
            if (!(row.Tag is PlotSignalCandidate cand)) return;

            using var dlg = new ColorDialog { Color = ParseHexColor(cand.Config.Color, Color.OrangeRed) };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            var hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            cand.Config.Color = hex;
            row.Cells["colColor"].Value = hex;
            ApplyColorCellStyle(row, hex);
            EmitLivePreview();
            EmitFocusedSignalRow();
        }

        private void SyncGridValuesToItems()
        {
            try
            {
                if (_grid.IsCurrentCellDirty)
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
                _grid.EndEdit();
            }
            catch { }

            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (!(row.Tag is PlotSignalCandidate cand)) continue;
                cand.Config.Enabled = Convert.ToBoolean(row.Cells["colEnabled"].Value ?? false);
                var label = Convert.ToString(row.Cells["colLabel"].Value) ?? "";
                cand.Config.Name = string.IsNullOrWhiteSpace(label)
                    ? $"{cand.Config.Component}_{cand.Config.Port}"
                    : label.Trim();
                cand.Config.YMin = ParseNullableDouble(row.Cells["colYMin"].Value);
                cand.Config.YMax = ParseNullableDouble(row.Cells["colYMax"].Value);
                cand.Config.LineStyle = Convert.ToString(row.Cells["colStyle"].Value) ?? "-";
            }
        }

        private void ApplySettingsToControls(PlotSettingsConfig settings)
        {
            _suppressPresetApply = true;
            try
            {
                var cfg = (settings ?? new PlotSettingsConfig()).Clone();
                _settings = cfg;

                int layoutIdx = _cmbLayout.Items.IndexOf(cfg.Layout);
                _cmbLayout.SelectedIndex = layoutIdx >= 0 ? layoutIdx : 0;

                decimal clamped = Math.Max(_numMaxPerGraph.Minimum, Math.Min(_numMaxPerGraph.Maximum, cfg.MaxPerGraph));
                _numMaxPerGraph.Value = clamped;
                _chkBalance.Checked = cfg.BalanceGraphs;
                _chkGrid.Checked = cfg.ShowGrid;
                _chkMaximized.Checked = cfg.StartMaximized;
                _txtTitle.Text = cfg.Title;
                _txtXLabel.Text = cfg.XLabel;
                _txtYLabel.Text = cfg.YLabel;

                UpdateMultiAxisControlsEnabled();
            }
            finally
            {
                _suppressPresetApply = false;
            }
        }

        private void UpdateMultiAxisControlsEnabled()
        {
            bool isMulti = string.Equals(
                Convert.ToString(_cmbLayout.SelectedItem) ?? "multiaxis",
                "multiaxis",
                StringComparison.OrdinalIgnoreCase);
            _numMaxPerGraph.Enabled = isMulti;
            _chkBalance.Enabled = isMulti;
        }

        private void SyncSettingsFromControls()
        {
            if (_suppressPresetApply) return;
            _settings.Layout = PlotSettingsConfig.NormalizeLayout(Convert.ToString(_cmbLayout.SelectedItem));
            _settings.MaxPerGraph = PlotSettingsConfig.ClampMaxPerGraph((int)_numMaxPerGraph.Value);
            _settings.BalanceGraphs = _chkBalance.Checked;
            _settings.ShowGrid = _chkGrid.Checked;
            _settings.StartMaximized = _chkMaximized.Checked;
            _settings.Title = string.IsNullOrWhiteSpace(_txtTitle.Text) ? "Simulation Signals" : _txtTitle.Text.Trim();
            _settings.XLabel = string.IsNullOrWhiteSpace(_txtXLabel.Text) ? "Time (s)" : _txtXLabel.Text.Trim();
            _settings.YLabel = string.IsNullOrWhiteSpace(_txtYLabel.Text) ? "Value" : _txtYLabel.Text.Trim();
        }

        private void OnLayoutSettingsControlChanged()
        {
            if (_suppressPresetApply) return;
            SyncSettingsFromControls();
            UpdateMultiAxisControlsEnabled();
            UpdateGroupLabels();
        }

        private void RefreshPresetCombo(string selectName = null)
        {
            _suppressPresetApply = true;
            try
            {
                _presets = PlotPresetStore.LoadAll(_presetStorePath);
                _cmbPreset.Items.Clear();
                _cmbPreset.Items.Add(T("PlotSignals.PresetCustom", "(Custom / Current)"));
                foreach (var p in _presets)
                {
                    _cmbPreset.Items.Add(p.Name);
                }

                int targetIdx = 0;
                if (!string.IsNullOrWhiteSpace(selectName))
                {
                    int found = _presets.FindIndex(p => string.Equals(p.Name, selectName, StringComparison.OrdinalIgnoreCase));
                    if (found >= 0) targetIdx = found + 1;
                }
                _cmbPreset.SelectedIndex = targetIdx;
                UpdateDeletePresetButtonState();
            }
            finally
            {
                _suppressPresetApply = false;
            }
        }

        private void UpdateDeletePresetButtonState()
        {
            int idx = _cmbPreset.SelectedIndex - 1;
            _btnDeletePreset.Enabled = idx >= 0 && idx < _presets.Count && !_presets[idx].IsBuiltIn;
        }

        private void ApplySelectedPreset()
        {
            if (_suppressPresetApply) return;
            UpdateDeletePresetButtonState();
            int idx = _cmbPreset.SelectedIndex - 1;
            if (idx < 0 || idx >= _presets.Count) return;

            var preset = _presets[idx];
            ApplySettingsToControls(preset.Settings);

            if (!preset.IsBuiltIn && preset.Signals != null && preset.Signals.Count > 0)
            {
                _items = PlotSignalCatalog.BuildSelectableCandidates(
                    _manager,
                    preset.Signals,
                    _chkIncludeInputs.Checked || preset.Signals.Any(s => string.Equals(s.Section, "inputs", StringComparison.OrdinalIgnoreCase)));
                PopulateGrid();
            }
            else
            {
                UpdateGroupLabels();
            }
        }

        private void OnSavePresetClicked()
        {
            SyncGridValuesToItems();
            SyncSettingsFromControls();

            string name = PromptPresetName();
            if (string.IsNullOrWhiteSpace(name)) return;

            try
            {
                var signalSnapshot = _items.Select(i => i.Config.Clone()).ToList();
                PlotPresetStore.SaveUserPreset(name, _settings, signalSnapshot, _presetStorePath);
                RefreshPresetCombo(name.Trim());
            }
            catch (Exception ex)
            {
                AppServices.MessageBox.ShowError(this, ex.Message, T("Common.MsgTitleError", "Error"));
            }
        }

        private void OnDeletePresetClicked()
        {
            int idx = _cmbPreset.SelectedIndex - 1;
            if (idx < 0 || idx >= _presets.Count || _presets[idx].IsBuiltIn) return;
            var name = _presets[idx].Name;
            if (PlotPresetStore.DeleteUserPreset(name, _presetStorePath))
            {
                RefreshPresetCombo();
            }
        }

        private string PromptPresetName()
        {
            using var dlg = new Form
            {
                Text = T("PlotSignals.SavePresetTitle", "Save Plot Preset"),
                ClientSize = new Size(340, 112),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent,
            };
            var lbl = new Label
            {
                Location = new Point(12, 12),
                AutoSize = true,
                Text = T("PlotSignals.SavePresetPrompt", "Preset name:"),
            };
            var txt = new TextBox
            {
                Location = new Point(12, 34),
                Size = new Size(314, 23),
                Text = $"Preset_{DateTime.Now:yyyyMMdd_HHmm}",
            };
            var btnOk = new Button
            {
                Text = T("Common.BtnOk", "OK"),
                DialogResult = DialogResult.OK,
                Location = new Point(160, 72),
                Size = new Size(80, 26),
            };
            var btnCancel = new Button
            {
                Text = T("Common.BtnCancel", "Cancel"),
                DialogResult = DialogResult.Cancel,
                Location = new Point(246, 72),
                Size = new Size(80, 26),
            };
            dlg.Controls.AddRange(new Control[] { lbl, txt, btnOk, btnCancel });
            dlg.AcceptButton = btnOk;
            dlg.CancelButton = btnCancel;
            return dlg.ShowDialog(this) == DialogResult.OK ? txt.Text.Trim() : null;
        }

        private void MoveSelected(int delta)
        {
            if (_grid.SelectedRows.Count == 0) return;
            if (!(_grid.SelectedRows[0].Tag is PlotSignalCandidate cand)) return;

            int idx = _items.IndexOf(cand);
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _items.Count) return;

            _items.RemoveAt(idx);
            _items.Insert(target, cand);
            PopulateGrid();

            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (ReferenceEquals(row.Tag, cand))
                {
                    row.Selected = true;
                    _grid.FirstDisplayedScrollingRowIndex = Math.Max(0, row.Index - 2);
                    break;
                }
            }
        }

        private void ApplyBulkSelection(bool wiredOnly, bool enableAllOutputs)
        {
            foreach (var item in _items)
            {
                if (wiredOnly)
                {
                    item.Config.Enabled = !item.IsSubsystemInternal && item.IsWired &&
                        string.Equals(item.Config.Section, "outputs", StringComparison.OrdinalIgnoreCase);
                }
                else if (enableAllOutputs)
                {
                    item.Config.Enabled = !item.IsSubsystemInternal &&
                        string.Equals(item.Config.Section, "outputs", StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    item.Config.Enabled = false;
                }
            }
            PopulateGrid();
        }

        private static Color ParseHexColor(string hex, Color fallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                    return ColorTranslator.FromHtml(hex.Trim());
            }
            catch { }
            return fallback;
        }

        private static void ApplyColorCellStyle(DataGridViewRow row, string hex)
        {
            var c = ParseHexColor(hex, Color.OrangeRed);
            var cell = row.Cells["colColor"];
            cell.Style.BackColor = c;
            double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            cell.Style.ForeColor = lum > 0.55 ? Color.Black : Color.White;
        }
    }
}
