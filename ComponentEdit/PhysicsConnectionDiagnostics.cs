using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PowerSimBuilder.ComponentEdit
{
    /// <summary>
    /// A single diagnostic message about a physics model connection issue.
    /// </summary>
    public class PhysicsDiagnostic
    {
        public string Severity { get; set; } = "warning";
        public string Message { get; set; } = "";
        public string ModelName { get; set; } = "";
        public int? LineNumber { get; set; }

        public override string ToString()
        {
            var prefix = Severity == "warning" ? "[!]" : "[i]";
            return $"{prefix} {ModelName}: {Message}";
        }
    }

    /// <summary>
    /// Analyzes Python code for physics model connection issues.
    /// Detects:
    ///   - Unconnected FMU inputs (silently default to 0.0)
    ///   - FMU outputs not in component ports (not visible on canvas)
    /// </summary>
    public static class PhysicsConnectionDiagnostics
    {
        /// <summary>
        /// Analyze the Python code for physics connection issues.
        /// </summary>
        /// <param name="pythonCode">Full Python source code of a component.</param>
        /// <returns>List of diagnostics, empty if no issues found.</returns>
        public static List<PhysicsDiagnostic> Analyze(string pythonCode)
        {
            var diagnostics = new List<PhysicsDiagnostic>();
            if (string.IsNullOrEmpty(pythonCode))
                return diagnostics;

            // 1. Parse component's input/output port names from self.inputs/self.outputs
            var componentInputs = ParsePortDictionaryKeys(pythonCode, "self.inputs");
            var componentOutputs = ParsePortDictionaryKeys(pythonCode, "self.outputs");

            // 2. Find all physics blocks and analyze each
            var blocks = FindPhysicsBlocks(pythonCode);
            foreach (var block in blocks)
            {
                AnalyzeBlock(block, componentInputs, componentOutputs, diagnostics);
            }

            return diagnostics;
        }

        /// <summary>
        /// Parse port names from a Python dictionary assignment:
        ///   self.inputs = {"key1": 0.0, "key2": 0.0}
        /// Also handles:
        ///   self.inputs = dict(key1=0.0, key2=0.0)
        /// </summary>
        /// <summary>
        /// Get component input port names from Python code (self.inputs = {...}).
        /// </summary>
        public static HashSet<string> GetComponentInputPorts(string pythonCode)
            => ParsePortDictionaryKeys(pythonCode, "self.inputs");

        /// <summary>
        /// Get component output port names from Python code (self.outputs = {...}).
        /// </summary>
        public static HashSet<string> GetComponentOutputPorts(string pythonCode)
            => ParsePortDictionaryKeys(pythonCode, "self.outputs");

        private static HashSet<string> ParsePortDictionaryKeys(string code, string varName)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);

            // Match: self.inputs = { ... }
            var dictPattern = varName + @"\s*=\s*\{([^}]+)\}";
            var dictMatch = Regex.Match(code, dictPattern);
            if (dictMatch.Success)
            {
                var dictContent = dictMatch.Groups[1].Value;
                // Extract quoted keys: "key":
                foreach (Match m in Regex.Matches(dictContent, @"[""']([^""']+)[""']\s*:"))
                {
                    keys.Add(m.Groups[1].Value);
                }
            }

            // Also match: self.inputs = dict(key1=0.0, key2=0.0)
            var dictCallPattern = varName + @"\s*=\s*dict\(([^)]+)\)";
            var dictCallMatch = Regex.Match(code, dictCallPattern);
            if (dictCallMatch.Success)
            {
                var dictContent = dictCallMatch.Groups[1].Value;
                foreach (Match m in Regex.Matches(dictContent, @"[""']([^""']+)[""']\s*:"))
                {
                    keys.Add(m.Groups[1].Value);
                }
            }

            return keys;
        }

        /// <summary>
        /// Find all physics blocks (between markers).
        /// Returns blocks with their content and start line number.
        /// </summary>
        private static List<PhysicsBlockRange> FindPhysicsBlocks(string code)
        {
            var blocks = new List<PhysicsBlockRange>();
            var lines = code.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            string currentModel = null;
            int? blockStartLine = null;
            int blockStartPos = 0;
            int pos = 0;

            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                // Detect start: # === physics: <name> (auto-inserted
                var startMatch = Regex.Match(line, @"#\s*===\s*physics:\s*(\w+)\s*\(auto-inserted");
                if (startMatch.Success && currentModel == null)
                {
                    currentModel = startMatch.Groups[1].Value;
                    blockStartLine = i + 1; // 1-based line number
                    blockStartPos = pos;
                }

                // Detect end: # === /physics: <name> ===
                if (currentModel != null)
                {
                    var endPattern = $@"#\s*===\s*/physics:\s*{Regex.Escape(currentModel)}\s*===";
                    if (Regex.IsMatch(line, endPattern))
                    {
                        var blockEndPos = pos + line.Length;
                        blocks.Add(new PhysicsBlockRange
                        {
                            ModelName = currentModel,
                            Content = code.Substring(blockStartPos, blockEndPos - blockStartPos),
                            StartLine = blockStartLine ?? 0,
                        });
                        currentModel = null;
                        blockStartLine = null;
                    }
                }

                pos += line.Length + 1; // +1 for newline
            }

            return blocks;
        }

        /// <summary>
        /// Analyze a single physics block for connection issues.
        /// </summary>
        private static void AnalyzeBlock(PhysicsBlockRange block,
            HashSet<string> componentInputs, HashSet<string> componentOutputs,
            List<PhysicsDiagnostic> diagnostics)
        {
            var content = block.Content;

            // Find all self.inputs.get("XXX", ...) calls — FMU input reads
            // These read from component input ports. If XXX doesn't exist → 0.0
            foreach (Match m in Regex.Matches(content, @"self\.inputs\.get\(""([^""]+)"""))
            {
                var portName = m.Groups[1].Value;
                if (!componentInputs.Contains(portName))
                {
                    diagnostics.Add(new PhysicsDiagnostic
                    {
                        Severity = "warning",
                        Message = $"Input '{portName}' has no matching component port -- will default to 0.0",
                        ModelName = block.ModelName,
                        LineNumber = block.StartLine,
                    });
                }
            }

            // Find all self.outputs["XXX"] = ... assignments — FMU output writes
            // These write to component output ports. If XXX doesn't exist → not on canvas
            foreach (Match m in Regex.Matches(content, @"self\.outputs\[""([^""]+)""\]\s*="))
            {
                var portName = m.Groups[1].Value;
                if (!componentOutputs.Contains(portName))
                {
                    diagnostics.Add(new PhysicsDiagnostic
                    {
                        Severity = "warning",
                        Message = $"Output '{portName}' not found in component outputs -- not visible on canvas",
                        ModelName = block.ModelName,
                        LineNumber = block.StartLine,
                    });
                }
            }
        }

        private class PhysicsBlockRange
        {
            public string ModelName { get; set; } = "";
            public string Content { get; set; } = "";
            public int StartLine { get; set; }
        }
    }
}
