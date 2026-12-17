using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PowerSimBuilder
{
    /// <summary>
    /// v2 project file schema. Supports ZIP archive (.psbproj) and
    /// single-file JSON (legacy compatible). All data is serializable.
    /// </summary>
    public class ProjectFileV2
    {
        [JsonPropertyName("schemaVersion")]
        public string SchemaVersion { get; set; } = "2.0";

        [JsonPropertyName("metadata")]
        public ProjectMetadata Metadata { get; set; } = new();

        [JsonPropertyName("components")]
        public List<ComponentInstanceV2> Components { get; set; } = new();

        [JsonPropertyName("connections")]
        public List<ConnectionV2> Connections { get; set; } = new();

        [JsonPropertyName("plotSignals")]
        public List<PlotSignalConfig> PlotSignals { get; set; }

        [JsonPropertyName("plotSettings")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PlotSettingsConfig PlotSettings { get; set; }
    }

    public class PlotSignalConfig
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("component")]
        public string Component { get; set; } = "";

        [JsonPropertyName("port")]
        public string Port { get; set; } = "";

        [JsonPropertyName("section")]
        public string Section { get; set; } = "outputs";

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("color")]
        public string Color { get; set; } = "#FF5733";

        [JsonPropertyName("lineStyle")]
        public string LineStyle { get; set; } = "-";

        [JsonPropertyName("yMin")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? YMin { get; set; }

        [JsonPropertyName("yMax")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? YMax { get; set; }

        public PlotSignalConfig Clone()
        {
            return new PlotSignalConfig
            {
                Name = Name,
                Component = Component,
                Port = Port,
                Section = string.IsNullOrEmpty(Section) ? "outputs" : Section,
                Enabled = Enabled,
                Color = Color,
                LineStyle = string.IsNullOrEmpty(LineStyle) ? "-" : LineStyle,
                YMin = YMin,
                YMax = YMax,
            };
        }
    }

    public class PlotSettingsConfig
    {
        [JsonPropertyName("layout")]
        public string Layout { get; set; } = "multiaxis";

        [JsonPropertyName("maxPerGraph")]
        public int MaxPerGraph { get; set; } = 4;

        [JsonPropertyName("balanceGraphs")]
        public bool BalanceGraphs { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = "Simulation Signals";

        [JsonPropertyName("xLabel")]
        public string XLabel { get; set; } = "Time (s)";

        [JsonPropertyName("yLabel")]
        public string YLabel { get; set; } = "Value";

        [JsonPropertyName("showGrid")]
        public bool ShowGrid { get; set; } = true;

        [JsonPropertyName("startMaximized")]
        public bool StartMaximized { get; set; } = true;

        [JsonPropertyName("legendLocation")]
        public string LegendLocation { get; set; } = "upper right";

        public static string NormalizeLayout(string layout)
        {
            var s = (layout ?? "").Trim().ToLowerInvariant();
            if (s == "stacked" || s == "overlay") return s;
            return "multiaxis";
        }

        public static int ClampMaxPerGraph(int value)
        {
            if (value < 1) return 1;
            if (value > 8) return 8;
            return value;
        }

        public PlotSettingsConfig Clone()
        {
            return new PlotSettingsConfig
            {
                Layout = NormalizeLayout(Layout),
                MaxPerGraph = ClampMaxPerGraph(MaxPerGraph),
                BalanceGraphs = BalanceGraphs,
                Title = string.IsNullOrWhiteSpace(Title) ? "Simulation Signals" : Title.Trim(),
                XLabel = string.IsNullOrWhiteSpace(XLabel) ? "Time (s)" : XLabel.Trim(),
                YLabel = string.IsNullOrWhiteSpace(YLabel) ? "Value" : YLabel.Trim(),
                ShowGrid = ShowGrid,
                StartMaximized = StartMaximized,
                LegendLocation = string.IsNullOrWhiteSpace(LegendLocation) ? "upper right" : LegendLocation.Trim(),
            };
        }

        public bool IsDefault()
        {
            return NormalizeLayout(Layout) == "multiaxis"
                && ClampMaxPerGraph(MaxPerGraph) == 4
                && !BalanceGraphs
                && string.Equals((Title ?? "").Trim(), "Simulation Signals", System.StringComparison.Ordinal)
                && string.Equals((XLabel ?? "").Trim(), "Time (s)", System.StringComparison.Ordinal)
                && string.Equals((YLabel ?? "").Trim(), "Value", System.StringComparison.Ordinal)
                && ShowGrid
                && StartMaximized
                && string.Equals((LegendLocation ?? "").Trim(), "upper right", System.StringComparison.Ordinal);
        }

        public bool EqualsSettings(PlotSettingsConfig other)
        {
            if (other == null) return IsDefault();
            var a = Clone();
            var b = other.Clone();
            return a.Layout == b.Layout
                && a.MaxPerGraph == b.MaxPerGraph
                && a.BalanceGraphs == b.BalanceGraphs
                && a.Title == b.Title
                && a.XLabel == b.XLabel
                && a.YLabel == b.YLabel
                && a.ShowGrid == b.ShowGrid
                && a.StartMaximized == b.StartMaximized
                && a.LegendLocation == b.LegendLocation;
        }
    }

    public class ProjectMetadata
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("description")]
        public string Description { get; set; } = "";

        [JsonPropertyName("createdAt")]
        public string CreatedAt { get; set; } = "";

        [JsonPropertyName("createdBy")]
        public string CreatedBy { get; set; } = "";

        [JsonPropertyName("dt")]
        public double Dt { get; set; } = 0.001;

        [JsonPropertyName("tEnd")]
        public double TEnd { get; set; } = 5.0;
    }

    public class ComponentInstanceV2
    {
        [JsonPropertyName("instanceName")]
        public string InstanceName { get; set; } = "";

        [JsonPropertyName("descriptor")]
        public ComponentDescriptor Descriptor { get; set; } = new();

        [JsonPropertyName("parameters")]
        public Dictionary<string, object> Parameters { get; set; } = new();

        [JsonPropertyName("location")]
        public PointData Location { get; set; } = new();

        [JsonPropertyName("physicsModelPath")]
        public string? PhysicsModelPath { get; set; }

        [JsonPropertyName("fmiType")]
        public string? FmiType { get; set; }
    }

    public class ConnectionV2
    {
        /// <summary>"instanceName.port" form, e.g. "plant.output".</summary>
        [JsonPropertyName("from")]
        public string From { get; set; } = "";

        [JsonPropertyName("to")]
        public string To { get; set; } = "";
    }

    public class PointData
    {
        [JsonPropertyName("x")]
        public int X { get; set; }

        [JsonPropertyName("y")]
        public int Y { get; set; }
    }
}