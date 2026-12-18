using System.Collections.Generic;
using System.Windows.Forms;

namespace PowerSimBuilder
{
    /// <summary>
    /// Represents an open canvas tab in MainForm (either the root main project tab
    /// or an opened subsystem internal block diagram tab).
    /// </summary>
    internal sealed class CanvasTabSession
    {
        public TabPage TabPage { get; set; }
        public DesignCanvas Canvas { get; set; }
        public CanvasManager Manager { get; set; }
        public ProjectSimulationWorkspace Workspace { get; set; }
        public string ProjectPath { get; set; } = "";
        public double CurrentTEnd { get; set; } = 5.0;
        public string LastExternalGeneratedDir { get; set; } = "";
        public bool IsRoot { get; set; }
        public string SubsystemName { get; set; } = "";
        public string SubsystemDir { get; set; } = "";
        public string InstanceLabel { get; set; } = "";
        public bool OpenedFromReconstruction { get; set; }
        public CanvasTabSession ParentSession { get; set; }
        public ComponentControl SourceComponent { get; set; }
        public List<BoundaryTestInputConfig> BoundaryTestInputs { get; set; } = new List<BoundaryTestInputConfig>();

        public Panel HeaderBanner { get; set; }
        public FlowLayoutPanel BreadcrumbPanel { get; set; }
        public Label HeaderInfoLabel { get; set; }
        public Button BtnBoundaryInputs { get; set; }
        public Button BtnSyncFromParent { get; set; }
        public Button BtnApplySubsystem { get; set; }
        public Button BtnCloseTab { get; set; }

        public List<ExternalFmu> LastMissingExternalFmus { get; set; } = new List<ExternalFmu>();
    }
}
