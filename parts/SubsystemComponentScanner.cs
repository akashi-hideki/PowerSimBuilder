#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace PowerSimBuilder;

/// <summary>
/// Scans user_components/*/subsystem.py and registers descriptors into
/// ComponentDescriptorDictionary (via reflection, mirroring
/// PhysicsComponentScanner).
/// </summary>
public static class SubsystemComponentScanner
{
    // Match `class Xxx(Component):`
    private static readonly Regex ClassRegex = new Regex(
        @"class\s+(\w+)\s*\(\s*Component\s*\)",
        RegexOptions.Compiled);

    // Match `self.inputs["..."] = 0.0` (assignment only, not usage)
    private static readonly Regex InputAssignRegex = new Regex(
        @"self\.inputs\[([""'])([^""']+)\1\]\s*=\s*0\.0",
        RegexOptions.Compiled);

    // Match `self.outputs["..."] = 0.0` (assignment only, not usage)
    private static readonly Regex OutputAssignRegex = new Regex(
        @"self\.outputs\[([""'])([^""']+)\1\]\s*=\s*0\.0",
        RegexOptions.Compiled);

    private static readonly Regex InputDictLiteralRegex = new Regex(
        @"self\.inputs\s*=\s*\{(?<body>[^}]*)\}",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex OutputDictLiteralRegex = new Regex(
        @"self\.outputs\s*=\s*\{(?<body>[^}]*)\}",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex DictKeyRegex = new Regex(
        @"([""'])([^""']+)\1\s*:",
        RegexOptions.Compiled);

    public static void ScanUserSubsystems(string projectDir)
    {
        var userDir = Path.Combine(projectDir, "user_components");
        if (!Directory.Exists(userDir)) return;

        var dictType = FindType("ComponentDescriptorDictionary");
        var registerMethods = dictType != null
            ? dictType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name is "Register" or "Add" or "AddOrUpdate" or "Set")
                .Where(m => m.GetParameters().Length == 1)
                .ToList()
            : new List<MethodInfo>();

        var descriptorType = FindType("ComponentDescriptor");

        IEnumerable<string> files;
        try
        {
            files = EnumerateActiveSubsystemFiles(userDir);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                "SubsystemComponentScanner: enumerate failed: " + ex.Message);
            return;
        }

        foreach (var subsystemPath in files)
        {
            try
            {
                var desc = ParseSubsystem(subsystemPath, descriptorType);
                if (desc == null) continue;

                foreach (var m in registerMethods)
                {
                    var pt = m.GetParameters()[0].ParameterType;
                    if (pt.IsInstanceOfType(desc))
                    {
                        m.Invoke(null, new object[] { desc });
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "Failed to load subsystem " + subsystemPath + ": " + ex.Message);
            }
        }
    }

    private static object? ParseSubsystem(string path, Type? descriptorType)
    {
        var src = File.ReadAllText(path);
        var cls = ClassRegex.Match(src);
        if (!cls.Success) return null;
        var className = cls.Groups[1].Value;

        var seenIn = new HashSet<string>(StringComparer.Ordinal);
        var inputs = new List<string>();
        foreach (Match dm in InputDictLiteralRegex.Matches(src))
        {
            foreach (Match km in DictKeyRegex.Matches(dm.Groups["body"].Value))
            {
                var name = km.Groups[2].Value;
                if (seenIn.Add(name)) inputs.Add(name);
            }
        }
        foreach (Match m in InputAssignRegex.Matches(src))
        {
            var name = m.Groups[2].Value;
            if (seenIn.Add(name)) inputs.Add(name);
        }

        var seenOut = new HashSet<string>(StringComparer.Ordinal);
        var outputs = new List<string>();
        foreach (Match dm in OutputDictLiteralRegex.Matches(src))
        {
            foreach (Match km in DictKeyRegex.Matches(dm.Groups["body"].Value))
            {
                var name = km.Groups[2].Value;
                if (seenOut.Add(name)) outputs.Add(name);
            }
        }
        foreach (Match m in OutputAssignRegex.Matches(src))
        {
            var name = m.Groups[2].Value;
            if (seenOut.Add(name)) outputs.Add(name);
        }

        if (descriptorType == null) return null;

        var obj = Activator.CreateInstance(descriptorType);
        if (obj == null) return null;

        SetProp(descriptorType, obj, "Id", "subsystem:" + className);
        SetProp(descriptorType, obj, "Name", className);
        SetProp(descriptorType, obj, "DisplayName", className);  // if it exists
        SetProp(descriptorType, obj, "Type", "Subsystem");
        SetProp(descriptorType, obj, "Category", "Subsystem");
        var (description, version, parameters, portMetadata) = ReadSubsystemMetadata(path, src, descriptorType);

        SetProp(descriptorType, obj, "Description", description);
        SetProp(descriptorType, obj, "Version", string.IsNullOrWhiteSpace(version) ? "1.0.0" : version);
        SetProp(descriptorType, obj, "SubsystemDir", Path.GetDirectoryName(path) ?? "");
        ApplyPackageManifestMetadata(Path.GetDirectoryName(path) ?? "", descriptorType, obj);
        SetProp(descriptorType, obj, "InputPorts", inputs.ToArray());
        SetProp(descriptorType, obj, "OutputPorts", outputs.ToArray());
        if (parameters.Count > 0)
        {
            SetParametersProp(descriptorType, obj, parameters);
        }
        if (portMetadata.Count > 0)
        {
            SetPortMetadataProp(descriptorType, obj, portMetadata);
        }
        return obj;
    }

    private static (
        string description,
        string version,
        List<(string Name, string Type, object? Default)> parameters,
        List<(string Direction, string Name, string InternalPort, string Description, string Unit)> portMetadata)
        ReadSubsystemMetadata(string pyPath, string pySrc, Type descriptorType)
    {
        var description = "";
        var version = "1.0.0";
        var parameters = new List<(string Name, string Type, object? Default)>();
        var portMetadata = new List<(string Direction, string Name, string InternalPort, string Description, string Unit)>();
        var yamlPath = Path.Combine(Path.GetDirectoryName(pyPath) ?? "", "subsystem.yaml");

        if (File.Exists(yamlPath))
        {
            var yamlLines = File.ReadAllLines(yamlPath);
            string section = "";
            string? currentKey = null;
            string? currentDefaultRaw = null;
            string? currentType = null;

            string? currentPortDir = null;
            string? currentPortName = null;
            string currentPortInternal = "";
            string currentPortDesc = "";
            string currentPortUnit = "";

            void FlushParam()
            {
                if (string.IsNullOrEmpty(currentKey)) return;
                var (typedVal, inferredType) = ParseYamlScalar(currentDefaultRaw, currentType);
                parameters.Add((currentKey!, inferredType, typedVal));
                currentKey = null;
                currentDefaultRaw = null;
                currentType = null;
            }

            void FlushPortMeta()
            {
                if (string.IsNullOrEmpty(currentPortDir) || string.IsNullOrEmpty(currentPortName)) return;
                portMetadata.Add((currentPortDir!, currentPortName!, currentPortInternal, currentPortDesc, currentPortUnit));
                currentPortName = null;
                currentPortInternal = "";
                currentPortDesc = "";
                currentPortUnit = "";
            }

            foreach (var rawLine in yamlLines)
            {
                var line = rawLine.TrimEnd();
                if (!line.StartsWith(" ") && !line.StartsWith("\t"))
                {
                    if (section == "parameters") FlushParam();
                    if (section == "port_metadata") FlushPortMeta();
                    currentPortDir = null;

                    var top = line.Trim();
                    if (top == "parameters:") section = "parameters";
                    else if (top == "port_metadata:") section = "port_metadata";
                    else section = "";

                    if (line.StartsWith("description:"))
                    {
                        description = UnquoteYamlScalar(line.Substring("description:".Length).Trim());
                    }
                    else if (line.StartsWith("version:"))
                    {
                        version = UnquoteYamlScalar(line.Substring("version:".Length).Trim());
                    }
                    continue;
                }

                var trimmed = line.Trim();
                if (trimmed == "{}" || string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("#"))
                    continue;

                if (section == "parameters")
                {
                    if (line.StartsWith("  ") && !line.StartsWith("    ") && trimmed.EndsWith(":"))
                    {
                        FlushParam();
                        currentKey = UnquoteYamlScalar(trimmed.Substring(0, trimmed.Length - 1).Trim());
                    }
                    else if (line.StartsWith("    ") && currentKey != null)
                    {
                        var colon = trimmed.IndexOf(':');
                        if (colon > 0)
                        {
                            var field = trimmed.Substring(0, colon).Trim();
                            var val = trimmed.Substring(colon + 1).Trim();
                            if (field == "default") currentDefaultRaw = val;
                            else if (field == "type") currentType = UnquoteYamlScalar(val);
                        }
                    }
                }
                else if (section == "port_metadata")
                {
                    if (line.StartsWith("  ") && !line.StartsWith("    "))
                    {
                        FlushPortMeta();
                        if (trimmed == "inputs:") currentPortDir = "input";
                        else if (trimmed == "outputs:") currentPortDir = "output";
                    }
                    else if (line.StartsWith("    ") && !line.StartsWith("      ") && trimmed.EndsWith(":") && currentPortDir != null)
                    {
                        FlushPortMeta();
                        currentPortName = UnquoteYamlScalar(trimmed.Substring(0, trimmed.Length - 1).Trim());
                    }
                    else if (line.StartsWith("      ") && currentPortName != null)
                    {
                        var colon = trimmed.IndexOf(':');
                        if (colon > 0)
                        {
                            var field = trimmed.Substring(0, colon).Trim();
                            var val = UnquoteYamlScalar(trimmed.Substring(colon + 1).Trim());
                            if (field == "internal") currentPortInternal = val;
                            else if (field == "description") currentPortDesc = val;
                            else if (field == "unit") currentPortUnit = val;
                        }
                    }
                }
            }
            if (section == "parameters") FlushParam();
            if (section == "port_metadata") FlushPortMeta();
        }

        // Fallback: parse self.parameters = { ... } from subsystem.py if YAML had none
        if (parameters.Count == 0)
        {
            var blockMatch = Regex.Match(
                pySrc,
                @"self\.parameters\s*=\s*\{(?<body>[^}]*)\}",
                RegexOptions.Singleline);
            if (blockMatch.Success)
            {
                var entryRegex = new Regex(
                    @"([""'])([^""']+)\1\s*:\s*([^,\r\n]+)",
                    RegexOptions.Compiled);
                foreach (Match em in entryRegex.Matches(blockMatch.Groups["body"].Value))
                {
                    var key = em.Groups[2].Value;
                    var rawVal = em.Groups[3].Value.Trim();
                    var (val, typ) = ParseYamlScalar(rawVal, null);
                    parameters.Add((key, typ, val));
                }
            }
        }

        return (description, version, parameters, portMetadata);
    }

    private static void SetPortMetadataProp(
        Type descriptorType,
        object obj,
        List<(string Direction, string Name, string InternalPort, string Description, string Unit)> items)
    {
        var prop = descriptorType.GetProperty("PortMetadataList");
        if (prop == null) return;
        var listObj = prop.GetValue(obj) as System.Collections.IList;
        var metaType = FindType("PortMetadata");
        if (listObj == null || metaType == null) return;

        foreach (var item in items)
        {
            var pm = Activator.CreateInstance(metaType);
            if (pm == null) continue;
            SetProp(metaType, pm, "Direction", item.Direction);
            SetProp(metaType, pm, "Name", item.Name);
            SetProp(metaType, pm, "InternalPort", item.InternalPort);
            SetProp(metaType, pm, "Description", item.Description);
            SetProp(metaType, pm, "Unit", item.Unit);
            listObj.Add(pm);
        }
    }

    private static void SetParametersProp(
        Type descriptorType,
        object obj,
        List<(string Name, string Type, object? Default)> items)
    {
        var prop = descriptorType.GetProperty("Parameters");
        if (prop == null) return;
        var listObj = prop.GetValue(obj) as System.Collections.IList;
        var paramDescType = FindType("ParameterDescriptor");
        if (listObj == null || paramDescType == null) return;

        foreach (var item in items)
        {
            var pd = Activator.CreateInstance(paramDescType);
            if (pd == null) continue;
            SetProp(paramDescType, pd, "Name", item.Name);
            SetProp(paramDescType, pd, "Type", item.Type);
            SetProp(paramDescType, pd, "DefaultValue", item.Default);
            listObj.Add(pd);
        }
    }

    private static string UnquoteYamlScalar(string raw)
    {
        if (raw.Length >= 2 && raw.StartsWith("\"") && raw.EndsWith("\""))
        {
            try
            {
                return System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? raw.Substring(1, raw.Length - 2);
            }
            catch
            {
                return raw.Substring(1, raw.Length - 2).Replace("\\\"", "\"");
            }
        }
        if (raw.Length >= 2 && raw.StartsWith("'") && raw.EndsWith("'"))
        {
            return raw.Substring(1, raw.Length - 2).Replace("''", "'");
        }
        return raw;
    }

    private static (object? value, string typeName) ParseYamlScalar(string? raw, string? explicitType)
    {
        if (raw == null) return ("", explicitType ?? "string");
        var t = raw.Trim();
        if (string.Equals(t, "true", StringComparison.OrdinalIgnoreCase))
            return (true, "bool");
        if (string.Equals(t, "false", StringComparison.OrdinalIgnoreCase))
            return (false, "bool");
        if (string.Equals(explicitType, "int", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv))
            return (iv, "int");
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var dv))
        {
            if (explicitType == "int" && int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iv2))
                return (iv2, "int");
            return (dv, "double");
        }
        return (UnquoteYamlScalar(t), explicitType ?? "string");
    }


    /// <summary>
    /// Load subsystem descriptors as a list (no reflection, no XML).
    /// Used by MainForm to populate ComponentPalette directly.
    /// </summary>
    public static System.Collections.Generic.List<ComponentDescriptor> LoadSubsystemDescriptors(string projectDir)
    {
        return LoadSubsystemDescriptorsFromRoot(Path.Combine(projectDir, "user_components"));
    }

    public static System.Collections.Generic.List<ComponentDescriptor> LoadAllSubsystemDescriptors(
        string projectDir,
        string? sharedSubsystemsDir = null)
    {
        var result = new System.Collections.Generic.List<ComponentDescriptor>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AppendFrom(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            foreach (var cd in LoadSubsystemDescriptorsFromRoot(root))
            {
                if (!string.IsNullOrWhiteSpace(cd.Name) && seenNames.Add(cd.Name))
                    result.Add(cd);
            }
        }

        AppendFrom(Path.Combine(projectDir, "user_components"));
        var shared = string.IsNullOrWhiteSpace(sharedSubsystemsDir)
            ? AppSettings.SharedSubsystemsRoot
            : sharedSubsystemsDir;
        AppendFrom(shared);
        return result;
    }

    private static System.Collections.Generic.List<ComponentDescriptor> LoadSubsystemDescriptorsFromRoot(string userDir)
    {
        var result = new System.Collections.Generic.List<ComponentDescriptor>();
        if (string.IsNullOrWhiteSpace(userDir) || !Directory.Exists(userDir)) return result;

        System.Collections.Generic.IEnumerable<string> files;
        try
        {
            files = EnumerateActiveSubsystemFiles(userDir);
        }
        catch { return result; }

        foreach (var path in files)
        {
            try
            {
                var desc = ParseSubsystem(path, typeof(ComponentDescriptor));
                if (desc is ComponentDescriptor cd) result.Add(cd);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    "LoadSubsystemDescriptors failed: " + path + " - " + ex.Message);
            }
        }
        return result;
    }

    private static void ApplyPackageManifestMetadata(string subDir, Type descriptorType, object obj)
    {
        if (string.IsNullOrWhiteSpace(subDir)) return;
        var manPath = Path.Combine(subDir, "manifest.json");
        if (!File.Exists(manPath)) return;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manPath));
            var root = doc.RootElement;
            string GetStr(string k) =>
                root.TryGetProperty(k, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (el.GetString() ?? "")
                    : "";
            var vendor = GetStr("vendor");
            var lic = GetStr("license");
            var pkgId = GetStr("package_id");
            var homepage = GetStr("homepage");
            var ipMode = GetStr("ip_mode");
            if (!string.IsNullOrEmpty(vendor)) SetProp(descriptorType, obj, "Vendor", vendor);
            if (!string.IsNullOrEmpty(lic)) SetProp(descriptorType, obj, "License", lic);
            if (!string.IsNullOrEmpty(pkgId)) SetProp(descriptorType, obj, "PackageId", pkgId);
            if (!string.IsNullOrEmpty(homepage)) SetProp(descriptorType, obj, "Homepage", homepage);
            if (!string.IsNullOrEmpty(ipMode)) SetProp(descriptorType, obj, "IpMode", ipMode);
        }
        catch { }
    }

    private static List<string> EnumerateActiveSubsystemFiles(string userDir)
    {
        var result = new List<string>();
        if (!Directory.Exists(userDir)) return result;
        foreach (var dir in Directory.GetDirectories(userDir))
        {
            var dirName = Path.GetFileName(dir);
            if (string.IsNullOrEmpty(dirName) || dirName.StartsWith(".")) continue;
            var candidate = Path.Combine(dir, "subsystem.py");
            if (File.Exists(candidate))
                result.Add(candidate);
        }
        return result;
    }

    private static void SetProp(Type t, object obj, string name, object? value)
    {
        var p = t.GetProperty(name);
        if (p != null && p.CanWrite)
        {
            try { p.SetValue(obj, value); } catch { }
        }
    }

    private static Type? FindType(string name)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var found = asm.GetTypes().FirstOrDefault(x => x.Name == name);
                if (found != null) return found;
            }
            catch { }
        }
        return null;
    }
}