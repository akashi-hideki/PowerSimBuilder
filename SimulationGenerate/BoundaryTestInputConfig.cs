using System.Globalization;

namespace PowerSimBuilder
{
    /// <summary>
    /// Standalone test excitation for an open boundary input port inside a
    /// subsystem simulation tab.
    /// </summary>
    public sealed class BoundaryTestInputConfig
    {
        public string InternalComponent { get; set; } = "";
        public string Port { get; set; } = "";
        public string ExternalPort { get; set; } = "";
        public bool Enabled { get; set; } = true;
        /// <summary>"constant" or "step"</summary>
        public string Mode { get; set; } = "constant";
        public double Value { get; set; } = 0.0;
        public double InitialValue { get; set; } = 0.0;
        public double StepTime { get; set; } = 1.0;

        public BoundaryTestInputConfig Clone()
        {
            return new BoundaryTestInputConfig
            {
                InternalComponent = InternalComponent,
                Port = Port,
                ExternalPort = ExternalPort,
                Enabled = Enabled,
                Mode = Mode,
                Value = Value,
                InitialValue = InitialValue,
                StepTime = StepTime,
            };
        }

        public string FormatShortSummary()
        {
            if (!Enabled) return "";
            if (string.Equals(Mode, "step", System.StringComparison.OrdinalIgnoreCase))
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:G}->{1:G} @{2:G}s",
                    InitialValue,
                    Value,
                    StepTime);
            }
            return string.Format(CultureInfo.InvariantCulture, "={0:G}", Value);
        }
    }

    /// <summary>
    /// Visual boundary port indicator rendered on a subsystem's internal Canvas.
    /// </summary>
    public sealed class BoundaryPortBadgeInfo
    {
        public string Component { get; set; } = "";
        public string Port { get; set; } = "";
        public bool IsInput { get; set; }
        public string ExternalPort { get; set; } = "";
        public string TestSummary { get; set; } = "";
    }
}
