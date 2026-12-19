using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PowerSimBuilder
{
    public sealed class SubsystemSourceResolution
    {
        public string SubsystemName { get; set; } = "";
        public string SubsystemDir { get; set; } = "";
        public string SourceProjectPath { get; set; } = "";
        public string DemoMainPath { get; set; } = "";
        public bool HasSourceProject => !string.IsNullOrEmpty(SourceProjectPath) && File.Exists(SourceProjectPath);
        public bool HasDemoMainFallback => !string.IsNullOrEmpty(DemoMainPath) && File.Exists(DemoMainPath);
        public bool CanOpen => HasSourceProject || HasDemoMainFallback;
    }

    /// <summary>
    /// Resolves editable subsystem block definitions (source_project.psbproj or legacy demo_main.py)
    /// and reconstructs CanvasModel graphs when only demo_main.py is present.
    /// </summary>
    public static class SubsystemSourceResolver
    {
        private static readonly Regex TEndRegex = new Regex(
            @"^\s*t_end\s*=\s*([0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex ComponentEntryRegex = new Regex(
            @"([""'])([^""']+)\1\s*:\s*([A-Za-z_][A-Za-z0-9_]*)\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex ParamAssignRegex = new Regex(
            @"^\s*components\[([""'])([^""']+)\1\]\.parameters\[([""'])([^""']+)\3\]\s*=\s*(.+?)\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex ConnectionRegex = new Regex(
            @"\{\s*['""]from['""]\s*:\s*['""]([^'""]+)['""]\s*,\s*['""]to['""]\s*:\s*['""]([^'""]+)['""]\s*\}",
            RegexOptions.Compiled);

        public static SubsystemSourceResolution Resolve(
            string subsystemName,
            string descriptorSubsystemDir = null,
            ProjectSimulationWorkspace activeWorkspace = null,
            string cwd = null)
        {
            var res = new SubsystemSourceResolution { SubsystemName = subsystemName ?? "" };
            if (string.IsNullOrWhiteSpace(subsystemName)) return res;

            var baseCwd = string.IsNullOrWhiteSpace(cwd) ? Directory.GetCurrentDirectory() : cwd;
            var candidateDirs = new List<string>();
            void AddDir(string d)
            {
                if (string.IsNullOrWhiteSpace(d)) return;
                try
                {
                    var full = Path.GetFullPath(d);
                    if (!candidateDirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                        candidateDirs.Add(full);
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(descriptorSubsystemDir))
                AddDir(descriptorSubsystemDir);
            if (activeWorkspace != null && !string.IsNullOrWhiteSpace(activeWorkspace.UserComponentsDir))
                AddDir(Path.Combine(activeWorkspace.UserComponentsDir, subsystemName));
            AddDir(Path.Combine(baseCwd, "user_components", subsystemName));
            if (!string.IsNullOrWhiteSpace(AppSettings.SharedSubsystemsRoot))
                AddDir(Path.Combine(AppSettings.SharedSubsystemsRoot, subsystemName));

            // 1. Prefer editable source_project.psbproj
            foreach (var dir in candidateDirs)
            {
                var srcProj = Path.Combine(dir, "source_project.psbproj");
                if (File.Exists(srcProj))
                {
                    res.SubsystemDir = dir;
                    res.SourceProjectPath = srcProj;
                    var dm = Path.Combine(dir, "demo_main.py");
                    if (File.Exists(dm)) res.DemoMainPath = dm;
                    return res;
                }
            }

            // 2. Fallback to demo_main.py (legacy subsystems like OvenController / AnalogFilter)
            foreach (var dir in candidateDirs)
            {
                var dm = Path.Combine(dir, "demo_main.py");
                if (File.Exists(dm))
                {
                    res.SubsystemDir = dir;
                    res.DemoMainPath = dm;
                    return res;
                }
            }

            res.SubsystemDir = candidateDirs.FirstOrDefault(Directory.Exists)
                ?? Path.Combine(baseCwd, "user_components", subsystemName);
            return res;
        }

        public static string ResolvePrimaryUserSubsystemDir(string subsystemName, string currentSubDir, string cwd = null)
        {
            var baseCwd = string.IsNullOrWhiteSpace(cwd) ? Directory.GetCurrentDirectory() : cwd;
            var canonical = Path.Combine(baseCwd, "user_components", subsystemName);
            if (Directory.Exists(canonical) || string.IsNullOrWhiteSpace(currentSubDir))
                return canonical;
            return currentSubDir;
        }

        public static bool TryReconstructCanvasModelFromDemoMain(
            string demoMainPath,
            IEnumerable<ComponentDescriptor> availableDescriptors,
            out CanvasModel model,
            out double tEnd,
            out string error)
        {
            model = null;
            tEnd = 5.0;
            error = "";

            if (string.IsNullOrWhiteSpace(demoMainPath) || !File.Exists(demoMainPath))
            {
                error = "demo_main.py not found.";
                return false;
            }

            var text = File.ReadAllText(demoMainPath);
            var tMatch = TEndRegex.Match(text);
            if (tMatch.Success && double.TryParse(tMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedTEnd) && parsedTEnd > 0)
            {
                tEnd = parsedTEnd;
            }

            var descriptors = (availableDescriptors ?? Enumerable.Empty<ComponentDescriptor>()).Where(d => d != null).ToList();
            var parsedComponents = ParseComponentsBlock(text);
            if (parsedComponents.Count == 0)
            {
                error = "No internal components could be parsed from demo_main.py.";
                return false;
            }

            var resultModel = new CanvasModel();
            var idToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            var fallbackInPorts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var fallbackOutPorts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var parsedConns = new List<(string FromId, string FromPort, string ToId, string ToPort)>();

            foreach (Match cm in ConnectionRegex.Matches(text))
            {
                var fromSpec = cm.Groups[1].Value;
                var toSpec = cm.Groups[2].Value;
                if (!TrySplitEndpoint(fromSpec, out var fromComp, out _, out var fromPort)) continue;
                if (!TrySplitEndpoint(toSpec, out var toComp, out _, out var toPort)) continue;

                parsedConns.Add((fromComp, fromPort, toComp, toPort));
                if (!fallbackOutPorts.TryGetValue(fromComp, out var outList))
                {
                    outList = new List<string>();
                    fallbackOutPorts[fromComp] = outList;
                }
                if (!outList.Contains(fromPort)) outList.Add(fromPort);

                if (!fallbackInPorts.TryGetValue(toComp, out var inList))
                {
                    inList = new List<string>();
                    fallbackInPorts[toComp] = inList;
                }
                if (!inList.Contains(toPort)) inList.Add(toPort);
            }

            int idx = 0;
            foreach (var (compId, className) in parsedComponents)
            {
                var desc = MatchDescriptor(className, descriptors);
                if (desc == null)
                {
                    desc = new ComponentDescriptor
                    {
                        Name = className,
                        Type = className,
                        InputPorts = fallbackInPorts.TryGetValue(compId, out var ins) ? ins.ToArray() : Array.Empty<string>(),
                        OutputPorts = fallbackOutPorts.TryGetValue(compId, out var outs) ? outs.ToArray() : Array.Empty<string>(),
                        Parameters = new List<ParameterDescriptor>(),
                    };
                }

                var pos = new Point(80 + (idx % 3) * 260, 80 + (idx / 3) * 200);
                var paramDict = new Dictionary<string, object>();
                if (desc.Parameters != null)
                {
                    foreach (var p in desc.Parameters)
                        paramDict[p.Name] = p.DefaultValue;
                }

                idToIndex[compId] = idx;
                idx++;

                resultModel.Components.Add(new ComponentModel
                {
                    Descriptor = desc,
                    InstanceName = compId,
                    Location = pos,
                    Parameters = paramDict,
                });
            }

            foreach (Match pm in ParamAssignRegex.Matches(text))
            {
                var compId = pm.Groups[2].Value;
                var paramName = pm.Groups[4].Value;
                var rawVal = pm.Groups[5].Value.Trim();
                if (idToIndex.TryGetValue(compId, out var compIndex))
                {
                    resultModel.Components[compIndex].Parameters[paramName] = ParsePythonLiteral(rawVal);
                }
            }

            foreach (var (fromComp, fromPort, toComp, toPort) in parsedConns)
            {
                if (!idToIndex.TryGetValue(fromComp, out var srcIdx)) continue;
                if (!idToIndex.TryGetValue(toComp, out var dstIdx)) continue;

                resultModel.Connections.Add(new ConnectionModel
                {
                    StartComponentIndex = srcIdx,
                    StartPort = fromPort,
                    EndComponentIndex = dstIdx,
                    EndPort = toPort,
                });
            }

            model = resultModel;
            return true;
        }

        private static List<(string Id, string ClassName)> ParseComponentsBlock(string text)
        {
            var result = new List<(string, string)>();
            int idx = text.IndexOf("components = {", StringComparison.Ordinal);
            if (idx < 0)
                idx = text.IndexOf("components={", StringComparison.Ordinal);
            if (idx < 0) return result;

            int braceStart = text.IndexOf('{', idx);
            if (braceStart < 0) return result;

            int depth = 0;
            int endIdx = -1;
            for (int i = braceStart; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        endIdx = i;
                        break;
                    }
                }
            }
            if (endIdx <= braceStart) return result;

            string block = text.Substring(braceStart + 1, endIdx - braceStart - 1);
            foreach (Match m in ComponentEntryRegex.Matches(block))
            {
                string id = m.Groups[2].Value;
                string cls = m.Groups[3].Value;
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(cls))
                    result.Add((id, cls));
            }
            return result;
        }

        private static ComponentDescriptor MatchDescriptor(string className, List<ComponentDescriptor> descriptors)
        {
            return descriptors.FirstOrDefault(d => string.Equals(d.Name, className, StringComparison.Ordinal))
                ?? descriptors.FirstOrDefault(d => string.Equals(d.Type, className, StringComparison.Ordinal))
                ?? descriptors.FirstOrDefault(d => string.Equals(NormalizeIdent(d.Name), className, StringComparison.OrdinalIgnoreCase))
                ?? descriptors.FirstOrDefault(d => string.Equals(NormalizeIdent(d.Type), className, StringComparison.OrdinalIgnoreCase));
        }

        private static string NormalizeIdent(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var chars = name.Where(char.IsLetterOrDigit).ToArray();
            return new string(chars);
        }

        private static bool TrySplitEndpoint(string spec, out string compId, out string section, out string port)
        {
            compId = "";
            section = "";
            port = "";
            if (string.IsNullOrWhiteSpace(spec)) return false;
            var firstDot = spec.IndexOf('.');
            if (firstDot <= 0) return false;
            var secondDot = spec.IndexOf('.', firstDot + 1);
            if (secondDot <= firstDot + 1 || secondDot >= spec.Length - 1) return false;

            compId = spec.Substring(0, firstDot);
            section = spec.Substring(firstDot + 1, secondDot - firstDot - 1);
            port = spec.Substring(secondDot + 1);
            return true;
        }

        private static object ParsePythonLiteral(string raw)
        {
            int hashIdx = raw.IndexOf('#');
            if (hashIdx >= 0 && !raw.StartsWith("\"") && !raw.StartsWith("'"))
                raw = raw.Substring(0, hashIdx).Trim();

            if (string.Equals(raw, "True", StringComparison.Ordinal)) return true;
            if (string.Equals(raw, "False", StringComparison.Ordinal)) return false;
            if ((raw.StartsWith("\"") && raw.EndsWith("\"")) || (raw.StartsWith("'") && raw.EndsWith("'")))
            {
                return raw.Length >= 2 ? raw.Substring(1, raw.Length - 2) : "";
            }
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv))
                return iv;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
                return dv;
            return raw;
        }
    }
}
