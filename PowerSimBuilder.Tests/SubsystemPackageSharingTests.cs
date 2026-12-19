using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace PowerSimBuilder.Tests
{
    public class SubsystemPackageSharingTests
    {
        private static string FindRepoRoot()
        {
            var dir = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "PowerSimBuilder.sln")))
                    return dir;
                dir = Path.GetDirectoryName(dir) ?? "";
            }
            return Directory.GetCurrentDirectory();
        }

        [Fact]
        public void ExportInspectImport_ZipAndSharedLibrary_EndToEndWorksCleanly()
        {
            var tmpRoot = Path.Combine(Path.GetTempPath(), "psb_subpkg_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpRoot);
            var prevShared = AppSettings.SharedSubsystemsRoot;
            var prevCwd = Directory.GetCurrentDirectory();
            try
            {
                var gainDesc = new ComponentDescriptor
                {
                    Name = "Gain",
                    Type = "Gain",
                    InputPorts = new[] { "input" },
                    OutputPorts = new[] { "output" },
                    Parameters = new List<ParameterDescriptor>
                    {
                        new ParameterDescriptor { Name = "gain", Type = "float", DefaultValue = 3.0 },
                    },
                };

                var srcProjPath = Path.Combine(tmpRoot, "gain_src.psbproj");
                StaTestRunner.Run(() =>
                {
                    using var dc = new DesignCanvas();
                    using var dp = new ComponentPalette();
                    var mgr = new CanvasManager(dc, dp);
                    mgr.AddComponent(gainDesc, new Point(40, 40));
                    mgr.GetAllComponents()[0].InstanceName = "g1";
                    var v2 = mgr.SaveModel().FromCanvasModel("VendorGain");
                    ProjectArchive.Save(srcProjPath, v2, new ProjectArchive.ArchiveOptions
                    {
                        IncludeComponents = false,
                        IncludeGenerated = false,
                        IncludeFmu = false,
                        IncludeRunHistory = false,
                    });
                });

                var srcUc = Path.Combine(tmpRoot, "author_uc");
                SubsystemExporter.Export(srcProjPath, "VendorGain", Path.Combine(srcUc, "VendorGain"),
                    version: "2.1.0", description: "Shared third-party gain");

                var zipPath = Path.Combine(tmpRoot, "dist", "VendorGain_v2.1.zip");
                var outPath = SubsystemExporter.ExportPackage(
                    "VendorGain",
                    zipPath,
                    srcUc,
                    new SubsystemExporter.SubsystemPackageExportOptions
                    {
                        IncludeDependencies = true,
                        IncludeSourceProject = false, // IP protected runtime-only
                        Vendor = "ThirdPartyLab",
                        License = "Apache-2.0",
                        Homepage = "https://example.invalid/thirdparty",
                        Tags = "gain,control",
                    });

                Assert.True(File.Exists(outPath));
                Assert.True(SubsystemExporter.LooksLikeSubsystemPackage(outPath));

                var inspection = SubsystemExporter.InspectPackage(outPath);
                Assert.Equal("VendorGain", inspection.Name);
                Assert.Equal("2.1.0", inspection.Version);
                Assert.Equal("ThirdPartyLab", inspection.Vendor);
                Assert.Equal("Apache-2.0", inspection.License);
                Assert.Equal("runtime_only", inspection.IpMode);
                Assert.False(inspection.HasSourceProject);
                Assert.Equal("verified", inspection.ChecksumStatus);
                Assert.Equal("clean", inspection.SafetyLevel);

                // Install into Shared Library under an alias so a project can resolve & localize it
                var sharedRoot = Path.Combine(tmpRoot, "shared_subsystems");
                AppSettings.SharedSubsystemsRoot = sharedRoot;
                SubsystemExporter.ImportPackage(outPath, sharedRoot, new SubsystemExporter.SubsystemPackageImportOptions
                {
                    Alias = "Partner_VendorGain",
                });

                var projWork = Path.Combine(tmpRoot, "consumer_proj");
                Directory.CreateDirectory(projWork);
                var descs = SubsystemComponentScanner.LoadAllSubsystemDescriptors(projWork, sharedRoot);
                var imported = Assert.Single(descs);
                Assert.Equal("Partner_VendorGain", imported.Name);
                Assert.Equal("ThirdPartyLab", imported.Vendor);
                Assert.Equal("Apache-2.0", imported.License);
                Assert.Equal("runtime_only", imported.IpMode);

                // Localizing dependencies copies the Shared Library subsystem into the project workspace
                StaTestRunner.Run(() =>
                {
                    using var pCanvas = new DesignCanvas();
                    using var pPalette = new ComponentPalette();
                    pPalette.AddComponent(imported);
                    var pMgr = new CanvasManager(pCanvas, pPalette);
                    pMgr.AddComponent(imported, new Point(120, 120));

                    var ws = new ProjectSimulationWorkspace(Path.Combine(projWork, "ws"), "", "ConsumerProj");
                    ws.LocalizeProjectDependencies(pMgr, FindRepoRoot());
                    Assert.True(File.Exists(Path.Combine(ws.UserComponentsDir, "Partner_VendorGain", "subsystem.py")));
                });
            }
            finally
            {
                AppSettings.SharedSubsystemsRoot = prevShared;
                Directory.SetCurrentDirectory(prevCwd);
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }

        [Fact]
        public void PackageDialogs_ExportAndImportReviewHandleSafetyCollisionAndOptions()
        {
            var tmpRoot = Path.Combine(Path.GetTempPath(), "psb_pkgdlg_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpRoot);
            try
            {
                var projUc = Path.Combine(tmpRoot, "proj_uc");
                var sharedUc = Path.Combine(tmpRoot, "shared_uc");
                Directory.CreateDirectory(Path.Combine(sharedUc, "SampleSub"));

                StaTestRunner.Run(() =>
                {
                    using var expDlg = new SubsystemPackageExportForm("SampleSub", "1.0.0", "Acme", "MIT");
                    expDlg.Show();
                    var chkSrc = Assert.IsType<CheckBox>(expDlg.Controls.Find("chkSubPkgIncludeSource", true)[0]);
                    chkSrc.Checked = false;
                    var rbZip = Assert.IsType<RadioButton>(expDlg.Controls.Find("rbSubPkgFormatZip", true)[0]);
                    rbZip.Checked = true;
                    var okBtn = Assert.IsType<Button>(expDlg.Controls.Find("btnSubPkgExportOk", true)[0]);
                    okBtn.PerformClick();
                    Assert.False(expDlg.ResultOptions.IncludeSourceProject);
                    Assert.Equal(".zip", expDlg.PreferredExtension);
                    Assert.Equal("Acme", expDlg.ResultOptions.Vendor);

                    // Import dialog detects collision in Shared destination until Alias or Overwrite is chosen
                    var report = new SubsystemExporter.SubsystemPackageInspection
                    {
                        PackagePath = Path.Combine(tmpRoot, "SampleSub.zip"),
                        PackageId = "acme.samplesub",
                        Name = "SampleSub",
                        ClassName = "SampleSub",
                        Version = "1.0.0",
                        Vendor = "Acme",
                        License = "MIT",
                        ChecksumStatus = "verified",
                        SafetyLevel = "caution",
                        SafetyWarnings = new List<SubsystemExporter.SubsystemPackageSafetyWarning>
                        {
                            new SubsystemExporter.SubsystemPackageSafetyWarning
                            {
                                File = "subsystem.py",
                                Line = 3,
                                Symbol = "subprocess",
                                Reason = "Spawns external OS processes",
                            },
                        },
                        Inputs = new List<string> { "u" },
                        Outputs = new List<string> { "y" },
                    };

                    using var impDlg = new SubsystemPackageImportForm(report, projUc, sharedUc);
                    impDlg.Show();
                    var installBtn = Assert.IsType<Button>(impDlg.Controls.Find("btnSubPkgImportOk", true)[0]);
                    Assert.False(installBtn.Enabled); // blocked on existing SampleSub in sharedUc

                    var chkAlias = Assert.IsType<CheckBox>(impDlg.Controls.Find("chkSubPkgUseAlias", true)[0]);
                    chkAlias.Checked = true;
                    Assert.True(installBtn.Enabled);

                    installBtn.PerformClick();
                    Assert.True(impDlg.InstallToSharedLibrary);
                    Assert.Equal("Acme_SampleSub", impDlg.ResultOptions.Alias);
                });
            }
            finally
            {
                try { Directory.Delete(tmpRoot, true); } catch { }
            }
        }
    }
}
