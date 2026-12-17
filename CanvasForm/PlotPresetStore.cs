using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerSimBuilder
{
    public sealed class PlotPresetEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonIgnore]
        public bool IsBuiltIn { get; set; }

        [JsonPropertyName("settings")]
        public PlotSettingsConfig Settings { get; set; } = new PlotSettingsConfig();

        [JsonPropertyName("signals")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<PlotSignalConfig> Signals { get; set; }
    }

    /// <summary>
    /// Built-in and user-saved plot display presets persisted in AppData.
    /// </summary>
    public static class PlotPresetStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };

        public static string DefaultStorePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PowerSimBuilder",
            "plot_presets.json");

        public static List<PlotPresetEntry> GetBuiltInPresets()
        {
            return new List<PlotPresetEntry>
            {
                new PlotPresetEntry
                {
                    Name = "Default (Multi-Axis, 4/graph)",
                    IsBuiltIn = true,
                    Settings = new PlotSettingsConfig
                    {
                        Layout = "multiaxis",
                        MaxPerGraph = 4,
                        BalanceGraphs = false,
                        Title = "Simulation Signals",
                        XLabel = "Time (s)",
                        YLabel = "Value",
                        ShowGrid = true,
                        StartMaximized = true,
                    },
                },
                new PlotPresetEntry
                {
                    Name = "Balanced Multi-Axis (3/graph)",
                    IsBuiltIn = true,
                    Settings = new PlotSettingsConfig
                    {
                        Layout = "multiaxis",
                        MaxPerGraph = 3,
                        BalanceGraphs = true,
                        Title = "Simulation Signals",
                        XLabel = "Time (s)",
                        YLabel = "Value",
                        ShowGrid = true,
                        StartMaximized = true,
                    },
                },
                new PlotPresetEntry
                {
                    Name = "Compact Multi-Axis (2/graph)",
                    IsBuiltIn = true,
                    Settings = new PlotSettingsConfig
                    {
                        Layout = "multiaxis",
                        MaxPerGraph = 2,
                        BalanceGraphs = true,
                        Title = "Simulation Signals",
                        XLabel = "Time (s)",
                        YLabel = "Value",
                        ShowGrid = true,
                        StartMaximized = true,
                    },
                },
                new PlotPresetEntry
                {
                    Name = "Stacked Subplots (1/row)",
                    IsBuiltIn = true,
                    Settings = new PlotSettingsConfig
                    {
                        Layout = "stacked",
                        MaxPerGraph = 4,
                        BalanceGraphs = false,
                        Title = "Simulation Signals",
                        XLabel = "Time (s)",
                        YLabel = "Value",
                        ShowGrid = true,
                        StartMaximized = true,
                    },
                },
                new PlotPresetEntry
                {
                    Name = "Single Overlay Axis",
                    IsBuiltIn = true,
                    Settings = new PlotSettingsConfig
                    {
                        Layout = "overlay",
                        MaxPerGraph = 4,
                        BalanceGraphs = false,
                        Title = "Simulation Signals",
                        XLabel = "Time (s)",
                        YLabel = "Value",
                        ShowGrid = true,
                        StartMaximized = true,
                    },
                },
            };
        }

        public static List<PlotPresetEntry> LoadUserPresets(string storePath = null)
        {
            var path = string.IsNullOrWhiteSpace(storePath) ? DefaultStorePath : storePath;
            try
            {
                if (!File.Exists(path)) return new List<PlotPresetEntry>();
                var json = File.ReadAllText(path, Encoding.UTF8);
                var items = JsonSerializer.Deserialize<List<PlotPresetEntry>>(json, JsonOptions);
                if (items == null) return new List<PlotPresetEntry>();
                var clean = new List<PlotPresetEntry>();
                foreach (var it in items)
                {
                    if (it == null || string.IsNullOrWhiteSpace(it.Name)) continue;
                    it.IsBuiltIn = false;
                    it.Settings = (it.Settings ?? new PlotSettingsConfig()).Clone();
                    if (it.Signals != null)
                        it.Signals = it.Signals.Where(s => s != null).Select(s => s.Clone()).ToList();
                    clean.Add(it);
                }
                return clean;
            }
            catch
            {
                return new List<PlotPresetEntry>();
            }
        }

        public static List<PlotPresetEntry> LoadAll(string storePath = null)
        {
            var list = GetBuiltInPresets();
            list.AddRange(LoadUserPresets(storePath));
            return list;
        }

        public static void SaveUserPreset(
            string name,
            PlotSettingsConfig settings,
            List<PlotSignalConfig> signals = null,
            string storePath = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Preset name cannot be empty.", nameof(name));

            var trimmed = name.Trim();
            var path = string.IsNullOrWhiteSpace(storePath) ? DefaultStorePath : storePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var userPresets = LoadUserPresets(path);
            userPresets.RemoveAll(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            userPresets.Add(new PlotPresetEntry
            {
                Name = trimmed,
                IsBuiltIn = false,
                Settings = (settings ?? new PlotSettingsConfig()).Clone(),
                Signals = signals != null
                    ? signals.Where(s => s != null).Select(s => s.Clone()).ToList()
                    : null,
            });

            var json = JsonSerializer.Serialize(userPresets, JsonOptions);
            File.WriteAllText(path, json, Encoding.UTF8);
        }

        public static bool DeleteUserPreset(string name, string storePath = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            var path = string.IsNullOrWhiteSpace(storePath) ? DefaultStorePath : storePath;
            if (!File.Exists(path)) return false;

            var userPresets = LoadUserPresets(path);
            int removed = userPresets.RemoveAll(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(userPresets, JsonOptions);
            File.WriteAllText(path, json, Encoding.UTF8);
            return true;
        }
    }
}
