using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace PowerSimBuilder
{
    public class ComponentPaletteStorage
    {
        private const string PalettesFolder = "Pallets";
        private const string FileName = "ComponentDescriptors.xml";
        private const string LogCategory = "ComponentPaletteStorage";

        public static List<ComponentDescriptor> LoadOrCreateDefault()
        {
            string filePath = GetFilePath();

            if (File.Exists(filePath))
            {
                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"Loading descriptors from: {filePath}");
                var loadedData = LoadFromFile(filePath);
                if (MergeMissingBuiltInDescriptors(loadedData))
                {
                    SaveToFile(loadedData, filePath);
                }
                LogDescriptors("Loaded", loadedData);
                return loadedData;
            }

            LogcatTraceHelper.Instance.SimpleMessage(LogCategory, "File not found. Loading default descriptors.");
            var defaultData = ComponentDescriptorDictionary.Descriptors.Values.ToList();
            SaveToFile(defaultData, filePath);
            LogDescriptors("Saved Default", defaultData);
            return defaultData;
        }

        public static void SaveDescriptors(List<ComponentDescriptor> descriptors)
        {
            string filePath = GetFilePath();
            LogDescriptors("Saving", descriptors);
            SaveToFile(descriptors, filePath);
            LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"Descriptors saved to: {filePath}");
        }

        private static string GetFilePath()
        {
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            string palettesDir = Path.Combine(appDir, PalettesFolder);

            if (!Directory.Exists(palettesDir))
            {
                Directory.CreateDirectory(palettesDir);
                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"Created directory: {palettesDir}");
            }

            return Path.Combine(palettesDir, FileName);
        }

        private static List<ComponentDescriptor> LoadFromFile(string filePath)
        {
            try
            {
                var serializer = new XmlSerializer(
                    typeof(List<ComponentDescriptor>),
                    new Type[]
                    {
                        typeof(ParameterDescriptor),
                        typeof(FaultCondition),
                        typeof(SerializableKeyValuePair),
                        typeof(SerializableValue)
                    }
                );

                using (var stream = new FileStream(filePath, FileMode.Open))
                {
                    var loaded = (List<ComponentDescriptor>)serializer.Deserialize(stream);
                    return ResetIconProperties(loaded);
                }
            }
            catch (Exception ex)
            {
                LogcatTraceHelper.Instance.LogError(LogCategory, $"Load failed: {ex.Message}");
                return ComponentDescriptorDictionary.Descriptors.Values.ToList();
            }
        }

        private static void SaveToFile(List<ComponentDescriptor> descriptors, string filePath)
        {
            try
            {
                var serializer = new XmlSerializer(
                    typeof(List<ComponentDescriptor>),
                    new Type[]
                    {
                        typeof(ParameterDescriptor),
                        typeof(FaultCondition),
                        typeof(SerializableKeyValuePair),
                        typeof(SerializableValue)
                    }
                );

                using (var stream = new FileStream(filePath, FileMode.Create))
                {
                    serializer.Serialize(stream, descriptors);
                }
            }
            catch (Exception ex)
            {
                LogcatTraceHelper.Instance.LogError(LogCategory, $"Save failed: {ex.Message}");
            }
        }

        private static List<ComponentDescriptor> ResetIconProperties(List<ComponentDescriptor> components)
        {
            foreach (var component in components)
            {
                component.Icon = null;
            }
            return components;
        }

        // デバッグ用: コンポーネントリストの内容をログ出力
        private static void LogDescriptors(string operation, List<ComponentDescriptor> descriptors)
        {
            if (descriptors == null)
            {
                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"{operation}: Descriptors is null");
                return;
            }

            LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"{operation} Descriptor Count: {descriptors.Count}");

            foreach (var component in descriptors)
            {
                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"Component: {component.Name} ({component.Type})");
                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"  Category: {component.Category}");
                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"  InputPorts: {string.Join(", ", component.InputPorts)}");
                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"  OutputPorts: {string.Join(", ", component.OutputPorts)}");

                if (component.Parameters != null)
                {
                    LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"  Parameters: {component.Parameters.Count}");
                    foreach (var param in component.Parameters)
                    {
                        LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"    {param.Name}: {param.DefaultValue} ({param.Type})");
                    }
                }
                else
                {
                    LogcatTraceHelper.Instance.SimpleMessage(LogCategory, "  Parameters: null");
                }
#if false
                if (component is FaultMonitorDescriptor faultMonitor)
                {
                    if (faultMonitor.Conditions != null)
                    {
                        LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"  Conditions: {faultMonitor.Conditions.Count}");
                        foreach (var condition in faultMonitor.Conditions)
                        {
                            LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"    Condition: {condition.ComponentName}.{condition.StateName}");
                            LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"      Type: {condition.ConditionType}");
                            
                            if (condition.Parameters != null && condition.Parameters.Count > 0)
                            {
                                LogcatTraceHelper.Instance.SimpleMessage(LogCategory, "      Parameters:");
                                foreach (var kvp in condition.Parameters)
                                {
                                    LogcatTraceHelper.Instance.SimpleMessage(LogCategory, $"        {kvp.Key}: {kvp.Value}");
                                }
                            }
                        }
                    }
                }
#endif
            }
        }

        internal static bool MergeMissingBuiltInDescriptors(List<ComponentDescriptor> loadedData)
        {
            if (loadedData == null) return false;
            bool changed = false;
            var existingTypes = new HashSet<string>(
                loadedData.Where(d => d != null && !string.IsNullOrEmpty(d.Type)).Select(d => d.Type),
                StringComparer.Ordinal);
            var existingNames = new HashSet<string>(
                loadedData.Where(d => d != null && !string.IsNullOrEmpty(d.Name)).Select(d => d.Name),
                StringComparer.Ordinal);

            foreach (var builtIn in ComponentDescriptorDictionary.Descriptors.Values)
            {
                if (!existingTypes.Contains(builtIn.Type) && !existingNames.Contains(builtIn.Name))
                {
                    loadedData.Add(builtIn);
                    existingTypes.Add(builtIn.Type);
                    existingNames.Add(builtIn.Name);
                    changed = true;
                }
                else
                {
                    var match = loadedData.FirstOrDefault(d => d != null && string.Equals(d.Type, builtIn.Type, StringComparison.Ordinal));
                    if (match != null && MergeDescriptorMembers(match, builtIn))
                    {
                        changed = true;
                    }
                }
            }

            // Ensure Controller Box also exposes irq_bindings parameter on cached XMLs
            var cb = loadedData.FirstOrDefault(d => d != null && string.Equals(d.Type, "ControllerBox", StringComparison.Ordinal));
            if (cb != null && cb.Parameters != null && !cb.Parameters.Any(p => string.Equals(p.Name, "irq_bindings", StringComparison.Ordinal)))
            {
                cb.Parameters.Add(new ParameterDescriptor
                {
                    Name = "irq_bindings",
                    Type = "string",
                    DefaultValue = ""
                });
                changed = true;
            }
            return changed;
        }

        private static bool MergeDescriptorMembers(ComponentDescriptor target, ComponentDescriptor builtIn)
        {
            if (target == null || builtIn == null) return false;
            bool changed = false;

            if (target.Parameters == null)
                target.Parameters = new List<ParameterDescriptor>();
            if (builtIn.Parameters != null)
            {
                foreach (var bp in builtIn.Parameters)
                {
                    if (!target.Parameters.Any(p => string.Equals(p.Name, bp.Name, StringComparison.Ordinal)))
                    {
                        target.Parameters.Add(new ParameterDescriptor
                        {
                            Name = bp.Name,
                            Type = bp.Type,
                            DefaultValue = bp.DefaultValue,
                        });
                        changed = true;
                    }
                }
            }

            if (builtIn.InputPorts != null)
            {
                var inList = (target.InputPorts ?? Array.Empty<string>()).ToList();
                foreach (var ip in builtIn.InputPorts)
                {
                    if (!inList.Contains(ip, StringComparer.Ordinal))
                    {
                        inList.Add(ip);
                        changed = true;
                    }
                }
                target.InputPorts = inList.ToArray();
            }

            if (builtIn.OutputPorts != null)
            {
                var outList = (target.OutputPorts ?? Array.Empty<string>()).ToList();
                foreach (var op in builtIn.OutputPorts)
                {
                    if (!outList.Contains(op, StringComparer.Ordinal))
                    {
                        outList.Add(op);
                        changed = true;
                    }
                }
                target.OutputPorts = outList.ToArray();
            }

            return changed;
        }
    }
}